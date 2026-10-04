using WinTune.Infrastructure;
using WinTune.Services;
using WinTune.ViewModels;

namespace WinTune.Tests;

/// <summary>
/// Guards the headless execution path.
/// </summary>
/// <remarks>
/// The first implementation called <c>ExecuteAsync(...).GetAwaiter().GetResult()</c> straight from
/// <c>OnStartup</c>. Because a WPF application installs a dispatcher synchronization context on the startup
/// thread, every <c>await</c> inside an operation posted its continuation back to that dispatcher — which was
/// blocked by the very call waiting for it. Purely synchronous commands (<c>--help</c>, <c>--list-ops</c>,
/// <c>--license-status</c>) returned instantly, which made the bug look like a slow operation rather than a
/// deadlock, and any real run hung indefinitely. These tests pin the two properties that keep it fixed.
/// </remarks>
public sealed class HeadlessExecutionTests
{
    [Fact]
    public void HasCommandLineArguments_DistinguishesWindowedFromHeadlessLaunch()
    {
        Assert.True(ProCliService.HasCommandLineArguments(["--help"]));
        Assert.False(ProCliService.HasCommandLineArguments([]));
    }

    [Fact]
    public void NoArguments_MeansNoCommandWasRequested()
    {
        // The cockpit must open when there is no command line, so Parse's result has to report no command.
        var options = ProCliService.Parse([]);

        Assert.False(options.HasCommand);
        Assert.False(options.HelpRequested);
    }

    [Fact]
    public async Task ExecuteAsync_WithoutACommandReturnsUsageErrorRatherThanRunning()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var options = ProCliService.Parse([]);

            var outcome = await container.Cli.ExecuteAsync(options);

            Assert.Equal(ExitCodes.UsageError, outcome.ExitCode);
            Assert.Contains("No command", outcome.StandardError);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ExecuteAsync_AnUnknownOperationFailsFastWithUsageError()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var options = ProCliService.Parse(["--run", "definitely-not-an-operation"]);

            var outcome = await container.Cli.ExecuteAsync(options);

            Assert.Equal(ExitCodes.UsageError, outcome.ExitCode);
            Assert.Contains("--list-ops", outcome.StandardError);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ExecuteAsync_AnUnknownFlagIsReportedRatherThanIgnored()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var options = ProCliService.Parse(["--not-a-flag"]);

            var outcome = await container.Cli.ExecuteAsync(options);

            Assert.Equal(ExitCodes.UsageError, outcome.ExitCode);
            Assert.Contains("Unrecognized argument", outcome.StandardError);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ExecuteAsync_ARunWithoutJsonStillPrintsTheOutcomeToTheConsole()
    {
        // BUG-023: without --json, a headless run printed only its stderr progress lines, so the findings -
        // the entire answer the operations produced - were invisible unless the caller knew to ask for
        // --json or to open the report file. A person running the tool needs the outcome on the console.
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-out-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var options = ProCliService.Parse(["--run", "crash-diagnostics"]);

            var original = Console.Out;
            var captured = new StringWriter();
            Console.SetOut(captured);
            string console;
            try
            {
                await container.Cli.ExecuteAsync(options);
                console = captured.ToString();
            }
            finally
            {
                Console.SetOut(original);
            }

            // The step's own line must be there: name, state label and summary, whatever the machine reports.
            Assert.Contains("Bug check and application crash history:", console, StringComparison.Ordinal);
            Assert.Contains("—", console, StringComparison.Ordinal);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ExecuteAsync_HelpAndVersionSucceed()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);

            var help = await container.Cli.ExecuteAsync(ProCliService.Parse(["--help"]));
            var version = await container.Cli.ExecuteAsync(ProCliService.Parse(["--version"]));

            Assert.Equal(ExitCodes.Success, help.ExitCode);
            Assert.Contains("Usage", help.StandardOutput);
            Assert.Equal(ExitCodes.Success, version.ExitCode);
            Assert.Contains("WinTune", version.StandardOutput);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ExecuteAsync_ListOperationsDescribesEveryCatalogEntry()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);

            var text = await container.Cli.ExecuteAsync(ProCliService.Parse(["--list-ops"]));
            var json = await container.Cli.ExecuteAsync(ProCliService.Parse(["--list-ops", "--json"]));

            Assert.Equal(ExitCodes.Success, text.ExitCode);
            Assert.Contains("full-check", text.StandardOutput);
            // Pro entries are listed too, with their tier, so a user can see what exists.
            Assert.Contains("custom-cleanup", text.StandardOutput);
            Assert.Contains("pro", text.StandardOutput);

            var parsed = System.Text.Json.JsonSerializer.Deserialize<List<OperationDescriptor>>(json.StandardOutput);
            Assert.NotNull(parsed);
            Assert.Contains(parsed!, d => d.Id == "full-check" && d.MinimumTier == "Community" && d.ReadOnly);
            Assert.Contains(parsed!, d => d.Id == "custom-cleanup" && d.MinimumTier == "Pro");
            // The contract fields must be present so a script can decide what it is about to run.
            Assert.All(parsed!, d =>
            {
                Assert.False(string.IsNullOrWhiteSpace(d.Risk));
                Assert.False(string.IsNullOrWhiteSpace(d.Escalation));
                Assert.False(string.IsNullOrWhiteSpace(d.Rollback));
            });
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ExecuteAsync_ReportsALicenseRequiredExitForPaidWork()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var options = ProCliService.Parse(["--run", "history-export-csv"]);

            var outcome = await container.Cli.ExecuteAsync(options);

            Assert.Equal(ExitCodes.LicenseRequired, outcome.ExitCode);
            Assert.Contains("license", outcome.StandardError, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ExecuteAsync_QuietSuppressesProgressButStillWritesReports()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var options = ProCliService.Parse(["--run", "storage-analyze", "--quiet"]);

            var outcome = await container.Cli.ExecuteAsync(options);

            Assert.Equal(ExitCodes.Success, outcome.ExitCode);
            // --quiet is progress-only: the JSON report must still be on disk.
            Assert.True(File.Exists(Path.Combine(container.Paths.ReportsDirectory, "latest-report.json")));
            Assert.True(File.Exists(Path.Combine(container.Paths.ReportsDirectory, "latest-report.html")));
            Assert.True(File.Exists(Path.Combine(container.Paths.ReportsDirectory, "latest-report.txt")));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ExecuteAsync_JsonModeEmitsAParsableEnvelope()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var options = ProCliService.Parse(["--run", "storage-analyze", "--json", "--quiet"]);
            var captured = new StringWriter();
            var original = Console.Out;
            Console.SetOut(captured);
            try
            {
                var outcome = await container.Cli.ExecuteAsync(options);
                Assert.Equal(ExitCodes.Success, outcome.ExitCode);
            }
            finally
            {
                Console.SetOut(original);
            }

            var json = captured.ToString();
            Assert.False(string.IsNullOrWhiteSpace(json));
            using var document = System.Text.Json.JsonDocument.Parse(json);
            Assert.Equal(0, document.RootElement.GetProperty("exitCode").GetInt32());
            Assert.Equal("storage-analyze", document.RootElement.GetProperty("profile").GetString());
            Assert.True(document.RootElement.GetProperty("steps").GetArrayLength() >= 1);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ExecuteAsync_CancellationIsReportedAsCancelled()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            using var cancellation = new CancellationTokenSource();
            await cancellation.CancelAsync();
            var options = ProCliService.Parse(["--run", "storage-analyze", "--quiet"]);

            var outcome = await container.Cli.ExecuteAsync(options, cancellation.Token);

            Assert.Equal(ExitCodes.Cancelled, outcome.ExitCode);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ExecuteAsync_LicenseStatusExitsThreeWhenUnlicensed()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);

            var outcome = await container.Cli.ExecuteAsync(ProCliService.Parse(["--license-status"]));

            Assert.Equal(ExitCodes.LicenseRequired, outcome.ExitCode);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ExecuteAsync_LicenseInstallThenStatusSucceeds()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var key = LicenseKeyIssuer.CreateKey(ProTier.Pro, "CLI Test");

            var install = await container.Cli.ExecuteAsync(ProCliService.Parse(["--license-install", key]));
            var status = await container.Cli.ExecuteAsync(ProCliService.Parse(["--license-status"]));

            Assert.Equal(ExitCodes.Success, install.ExitCode);
            // Without --json the status command writes its human-readable summary to stderr, so that is
            // where the tier name appears.
            Assert.Equal(ExitCodes.Success, status.ExitCode);
            Assert.Contains("Pro", status.StandardOutput + status.StandardError);

            var remove = await container.Cli.ExecuteAsync(ProCliService.Parse(["--license-remove"]));
            Assert.Equal(ExitCodes.Success, remove.ExitCode);
            Assert.False(container.Licensing.Current().Valid);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ExecuteAsync_InvalidLicenseKeyIsRejected()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);

            var outcome = await container.Cli.ExecuteAsync(ProCliService.Parse(["--license-install", "WT1-LIC1bogus.bogus"]));

            Assert.Equal(ExitCodes.OperationFailed, outcome.ExitCode);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ExecuteAsync_MissingRunbookFileIsAUsageError()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var missing = Path.Combine(root, "no-such-runbook.json");

            var outcome = await container.Cli.ExecuteAsync(ProCliService.Parse(["--profile-file", missing]));

            Assert.Equal(ExitCodes.UsageError, outcome.ExitCode);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ExecuteAsync_BuiltInProfileRunsAndRecordsHistory()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var options = ProCliService.Parse(["--profile", "diagnose", "--quiet"]);

            var outcome = await container.Cli.ExecuteAsync(options);

            Assert.Equal(ExitCodes.Success, outcome.ExitCode);
            Assert.NotEmpty(container.History.Read(50));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ViewModelProFeatureList_DescribesEveryPaidCapability()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-headless-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var viewModel = new MainViewModel(container);

            // The Free tier must still list the paid features rather than hide them.
            Assert.NotEmpty(viewModel.ProFeatures);
            Assert.All(viewModel.ProFeatures, feature => Assert.False(string.IsNullOrWhiteSpace(feature.Title)));
            Assert.Equal("WinTune Community", viewModel.LicenseTierLabel);
            Assert.True(viewModel.IsFreeTier);
            Assert.False(viewModel.IsProUnlocked);
            Assert.Equal("COMMUNITY", viewModel.ProBadge);
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
    }
}