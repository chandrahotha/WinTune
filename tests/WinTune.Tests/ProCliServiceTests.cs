using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public sealed class ProCliServiceTests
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

    [Fact]
    public void Parse_ReadsSingleRunCommand()
    {
        var options = ProCliService.Parse(["--run", "full-check", "--json", "--quiet"]);

        Assert.Equal("full-check", options.Operation);
        Assert.True(options.Json);
        Assert.True(options.Quiet);
        Assert.Empty(options.UnknownArguments);
        Assert.True(options.HasCommand);
    }

    [Fact]
    public void Parse_RecordsUnknownArgumentsInsteadOfIgnoringThem()
    {
        var options = ProCliService.Parse(["--run", "alpha", "--nonsense"]);

        Assert.Equal(["--nonsense"], options.UnknownArguments);
    }

    [Fact]
    public void Parse_HandlesLicenseCommands()
    {
        var install = ProCliService.Parse(["--license-install", "WT1-abc"]);
        var remove = ProCliService.Parse(["--license-remove"]);
        var status = ProCliService.Parse(["--license-status"]);

        Assert.Equal("WT1-abc", install.LicenseKey);
        Assert.True(remove.LicenseRemove);
        Assert.Equal("current", status.LicenseStatus);
    }

    [Fact]
    public void Parse_FlagWithoutValueIsRecordedAsUnknown()
    {
        var options = ProCliService.Parse(["--run"]);

        Assert.Contains("--run", options.UnknownArguments);
        Assert.Null(options.Operation);
    }

    [Theory]
    [InlineData("safe")]
    [InlineData("SAFE")]
    [InlineData("diagnose")]
    [InlineData("health")]
    public void BuiltInProfile_ResolvesShippedProfiles(string name)
    {
        Assert.NotNull(ProCliService.BuiltInProfile(name));
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("")]
    public void BuiltInProfile_ReturnsNullForUnknownName(string name)
    {
        Assert.Null(ProCliService.BuiltInProfile(name));
    }

    [Fact]
    public void BuiltInProfile_SafeProfileOnlyUsesFreeOperations()
    {
        var profile = ProCliService.BuiltInProfile("safe");

        Assert.NotNull(profile);
        Assert.All(profile!.Steps, step => Assert.DoesNotContain(step.OperationId, new[] { "custom-cleanup", "delta" }));
    }

    [Fact]
    public void InlineProfileJson_WrapsBareOperationName()
    {
        var json = ProCliService.InlineProfileJson("full-check");

        Assert.Contains("full-check", json);
        Assert.StartsWith("{", json);
    }

    [Fact]
    public void InlineProfileJson_PassesJsonThroughUnchanged()
    {
        const string json = """{"name":"x","steps":["alpha"]}""";

        Assert.Equal(json, ProCliService.InlineProfileJson(json));
    }

    [Fact]
    public void MapExitCode_MapsEachResultKindToItsDocumentedCode()
    {
        Assert.Equal(ExitCodes.Success, ProCliService.MapExitCode(OperationResultKind.Completed, false));
        Assert.Equal(ExitCodes.Success, ProCliService.MapExitCode(OperationResultKind.Fixed, false));
        Assert.Equal(ExitCodes.Success, ProCliService.MapExitCode(OperationResultKind.Information, false));
        Assert.Equal(ExitCodes.OperationFailed, ProCliService.MapExitCode(OperationResultKind.Failed, false));
        Assert.Equal(ExitCodes.UserActionRequired, ProCliService.MapExitCode(OperationResultKind.UserActionRequired, false));
        Assert.Equal(ExitCodes.Cancelled, ProCliService.MapExitCode(OperationResultKind.Completed, true));
        Assert.Equal(ExitCodes.PartialSuccess, ProCliService.MapExitCode(OperationResultKind.PartialSuccess, false));
        Assert.Equal(ExitCodes.RebootRequired, ProCliService.MapExitCode(OperationResultKind.Completed, false, rebootRequired: true));
        Assert.Equal(ExitCodes.OperationFailed, ProCliService.MapExitCode(OperationResultKind.RolledBack, false));
        // A failure outranks a pending restart: the caller must see that the operation failed, not only that a
        // restart is due.
        Assert.Equal(ExitCodes.OperationFailed, ProCliService.MapExitCode(OperationResultKind.Failed, false, rebootRequired: true));
    }

    [Fact]
    public void ExitCodes_AreDistinctAndDocumented()
    {
        var codes = new[] { ExitCodes.Success, ExitCodes.UsageError, ExitCodes.LicenseRequired, ExitCodes.OperationFailed, ExitCodes.UserActionRequired, ExitCodes.PartialSuccess, ExitCodes.RebootRequired, ExitCodes.Cancelled, ExitCodes.InternalError };
        Assert.Equal(codes.Length, codes.Distinct().Count());
    }

    [Fact]
    public void HelpText_DocumentsEveryExitCode()
    {
        var help = ProCliService.HelpText();

        foreach (var code in new[] { ExitCodes.UsageError, ExitCodes.LicenseRequired, ExitCodes.OperationFailed, ExitCodes.UserActionRequired, ExitCodes.PartialSuccess, ExitCodes.RebootRequired, ExitCodes.Cancelled, ExitCodes.InternalError })
            Assert.Contains(code.ToString(), help);
    }

    [Fact]
    public void HelpText_AdvertisesHeadlessProfileUsage()
    {
        var help = ProCliService.HelpText();

        Assert.Contains("--profile", help);
        Assert.Contains("--list-ops", help);
        Assert.Contains("offline", help, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProcessExecutor_RecordsEveryInvocation()
    {
        var executor = new FakeExecutor();

        var result = await executor.RunAsync("schtasks.exe", "/Query");

        Assert.True(result.Success);
        Assert.Single(executor.Invocations);
    }
}