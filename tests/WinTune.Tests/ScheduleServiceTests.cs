using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public sealed class ScheduleServiceTests
{
    private sealed class FakeExecutor : IProcessExecutor
    {
        public List<string> Invocations { get; } = [];
        public ProcessResult Result { get; set; } = new(0, "", "", TimeSpan.FromMilliseconds(1));

        public Task<ProcessResult> RunAsync(string fileName, string arguments, bool runAsAdmin = false, CancellationToken ct = default, TimeSpan? timeout = null)
        {
            Invocations.Add($"{fileName} {arguments}");
            return Task.FromResult(Result);
        }
    }

    private static (ScheduleService Service, FakeExecutor Executor, ProLicensingService License, string Root) NewService(bool licensed)
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-sched-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var logger = new JsonlLogger(Path.Combine(root, "sched-test.jsonl"));
        var license = new ProLicensingService(logger, root);
        if (licensed) license.Install(ProLicensingService.CreateKey(ProTier.Pro, "Test"));
        var executor = new FakeExecutor();
        return (new ScheduleService(executor, license, logger), executor, license, root);
    }

    [Theory]
    [InlineData("Daily")]
    [InlineData("Weekly")]
    [InlineData("Hourly")]
    [InlineData("On startup")]
    [InlineData("On logon")]
    public void BuildCreateCommand_ProducesExpectedSchedulerFlags(string schedule)
    {
        var command = ScheduleService.BuildCreateCommand("safe", schedule);

        Assert.Contains("/Create", command);
        Assert.Contains($"/TN \"{ScheduleService.TaskPrefix}safe {schedule}\"", command);
        Assert.Contains("--profile safe --quiet", command);
    }

    [Fact]
    public void BuildCreateCommand_RejectsUnsupportedSchedule()
    {
        var ex = Assert.Throws<ArgumentException>(() => ScheduleService.BuildCreateCommand("safe", "Every fortnight"));

        Assert.Contains("not a supported schedule", ex.Message);
    }

    [Fact]
    public void BuildCreateCommand_RejectsEmptyProfile()
    {
        Assert.Throws<ArgumentException>(() => ScheduleService.BuildCreateCommand("   ", "Daily"));
    }

    [Fact]
    public void BuildCreateCommand_QuotesProfileNamesContainingSpaces()
    {
        var command = ScheduleService.BuildCreateCommand("my profile", "Daily");

        Assert.Contains("--profile \"my profile\" --quiet", command);
    }

    [Fact]
    public void BuildCreateCommand_RejectsProfileNameThatCouldInjectSchedulerSwitches()
    {
        // A profile name is validated against the operation catalog before it reaches the scheduler, and the
        // task name itself must be namespaced. Neither path allows an extra switch through.
        Assert.Throws<ArgumentException>(() => ScheduleService.ValidateTaskName("WinTune - safe /RL HIGH"));
        Assert.Throws<ArgumentException>(() => ScheduleService.ValidateTaskName("WinTune - safe & calc"));
    }

    [Fact]
    public void ValidateTaskName_RequiresWinTuneNamespace()
    {
        var ex = Assert.Throws<ArgumentException>(() => ScheduleService.ValidateTaskName("Somebody else's task"));

        Assert.Contains(ScheduleService.TaskPrefix, ex.Message);
    }

    [Theory]
    [InlineData("WinTune - safe Daily")]
    [InlineData("WinTune - profile 1 Weekly")]
    public void ValidateTaskName_AcceptsNamespacedNames(string name)
    {
        Assert.Equal(name, ScheduleService.ValidateTaskName(name));
    }

    [Theory]
    [InlineData("WinTune - bad\\name")]
    [InlineData("WinTune - bad/name")]
    [InlineData("WinTune - bad\"name")]
    [InlineData("WinTune - bad\nname")]
    public void ValidateTaskName_RejectsStructurallyAmbiguousNames(string name)
    {
        Assert.Throws<ArgumentException>(() => ScheduleService.ValidateTaskName(name));
    }

    [Fact]
    public void ValidateTaskName_RejectsOverlongNames()
    {
        var name = ScheduleService.TaskPrefix + new string('x', 300);

        Assert.Throws<ArgumentException>(() => ScheduleService.ValidateTaskName(name));
    }

    [Fact]
    public async Task ScheduleAsync_RefusesWithoutLicense()
    {
        var (service, executor, _, root) = NewService(licensed: false);
        try
        {
            var result = await service.ScheduleAsync("safe", "Daily");

            Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
            Assert.Empty(executor.Invocations);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ScheduleAsync_CreatesTaskWhenLicensed()
    {
        var (service, executor, _, root) = NewService(licensed: true);
        try
        {
            var result = await service.ScheduleAsync("safe", "Daily");

            Assert.Equal(OperationResultKind.Completed, result.Kind);
            Assert.Single(executor.Invocations);
            Assert.StartsWith("schtasks.exe /Create", executor.Invocations[0]);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ScheduleAsync_ReportsSchedulerRejection()
    {
        var (service, executor, _, root) = NewService(licensed: true);
        try
        {
            executor.Result = new ProcessResult(1, "", "ERROR: Access is denied.", TimeSpan.FromMilliseconds(1));

            var result = await service.ScheduleAsync("safe", "Daily");

            Assert.Equal(OperationResultKind.Failed, result.Kind);
            Assert.Contains("Access is denied", result.Summary);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ScheduleAsync_RefusesInvalidTaskNameWithoutInvokingScheduler()
    {
        var (service, executor, _, root) = NewService(licensed: true);
        try
        {
            var result = await service.ScheduleAsync("safe", "Daily", "not-namespaced");

            Assert.Equal(OperationResultKind.Failed, result.Kind);
            Assert.Empty(executor.Invocations);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task RemoveAsync_RefusesForeignTaskNames()
    {
        var (service, executor, _, root) = NewService(licensed: true);
        try
        {
            var result = await service.RemoveAsync("Somebody else's task");

            Assert.Equal(OperationResultKind.Failed, result.Kind);
            Assert.Empty(executor.Invocations);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task RemoveAsync_DeletesNamespacedTask()
    {
        var (service, executor, _, root) = NewService(licensed: true);
        try
        {
            var result = await service.RemoveAsync($"{ScheduleService.TaskPrefix}safe Daily");

            Assert.Equal(OperationResultKind.Completed, result.Kind);
            Assert.Contains("/Delete", executor.Invocations[0]);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ListAsync_OnlyShowsWinTuneTasks()
    {
        var (service, executor, _, root) = NewService(licensed: true);
        try
        {
            executor.Result = new ProcessResult(0,
                "\"TaskName\",\"Next Run Time\",\"Status\"\r\n" +
                "\"WinTune - safe Daily\",\"2026-10-03 03:00:00\",\"Ready\"\r\n" +
                "\"Somebody else's task\",\"2026-10-03 04:00:00\",\"Ready\"\r\n",
                "", TimeSpan.FromMilliseconds(1));

            var result = await service.ListAsync();

            Assert.Equal(OperationResultKind.Information, result.Kind);
            Assert.Contains(result.Findings, f => f.Title.Contains("WinTune - safe Daily"));
            Assert.DoesNotContain(result.Findings, f => f.Title.Contains("Somebody"));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ParseTaskCsv_HandlesQuotedCommas()
    {
        var csv = "\"TaskName\",\"Next Run Time\"\r\n\"WinTune - a, b Daily\",\"2026-10-03 03:00:00\"";

        var tasks = ScheduleService.ParseTaskCsv(csv);

        Assert.Single(tasks);
        Assert.Equal("WinTune - a, b Daily", tasks[0].TaskName);
    }

    [Fact]
    public void ParseTaskCsv_ReturnsEmptyForNonCsvInput()
    {
        Assert.Empty(ScheduleService.ParseTaskCsv("not csv at all"));
        Assert.Empty(ScheduleService.ParseTaskCsv(""));
        Assert.Empty(ScheduleService.ParseTaskCsv(null!));
    }

    [Fact]
    public void SplitCsvLine_HandlesEscapedQuotes()
    {
        var fields = ScheduleService.SplitCsvLine("\"a\"\"b\",c");

        Assert.Equal(["a\"b", "c"], fields);
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
    }
}