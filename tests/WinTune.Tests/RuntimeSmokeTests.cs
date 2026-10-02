using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public class RuntimeSmokeTests
{
    [Fact]
    public async Task FullCheck_RunsRealDiagnosePipeline_OnThisMachine()
    {
        var paths = AppDataPaths.Create();
        var logger = new JsonlLogger(paths.LogFile);
        var ps = new PowerShellRunner(new ProcessRunner(logger));
        var health = new SystemHealthService(ps);
        var cleanup = new CleanupService(logger);
        var storage = new StorageService(ps, new DuplicateFileService());
        var network = new NetworkService(logger, new ProcessRunner(logger));
        var repair = new RepairService(logger, new ProcessRunner(logger), ps, new SafetyService(logger, ps));
        var optimization = new OptimizationService(new ProcessRunner(logger));
        var developer = new DeveloperCleanupService(logger);
        var docker = new DockerService(new ProcessRunner(logger));
        var devices = new DeviceService(logger, ps);
        var startup = new StartupService(ps);
        var browsers = new BrowserCleanupService(logger);
        var security = new SecurityService(ps);
        var events = new EventDiagnosticsService(ps);
        var performance = new PerformanceService(ps);
        var peripherals = new PeripheralRepairService(ps, new ProcessRunner(logger));
        var power = new PowerService(new ProcessRunner(logger), ps);
        var windowsServices = new WindowsServiceHealthService(ps);
        var maintenance = new MaintenanceService(health, cleanup, storage, network, repair, optimization, developer, docker, devices, startup, browsers, security, events, performance, peripherals, power, windowsServices);

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ctx = new OperationContext("Runtime smoke full check", logger);
        var result = await maintenance.FullCheckAsync(ctx, cts.Token);

        Assert.NotEqual(OperationResultKind.Failed, result.Kind);
        Assert.True(result.Events.Count > 0, "Full Check should emit diagnostic events.");
        Assert.True(File.Exists(paths.LogFile), "Logger should have written the JSONL log.");

        // Mirror the ViewModel Finish() pipeline: save report + record history.
        var history = new HistoryService(paths.Root);
        var reports = new ReportService(logger, paths.ReportsDirectory, history);
        var reportPath = reports.Save(result);
        Assert.True(File.Exists(reportPath), "HTML report should be written at runtime.");
        Assert.True(File.Exists(Path.ChangeExtension(reportPath, ".json")), "JSON report should be written at runtime.");
        Assert.True(File.Exists(Path.ChangeExtension(reportPath, ".txt")), "Text report should be written at runtime.");
        Assert.Contains(history.Read(10), e => e.OperationId == result.OperationId);
    }

    [Fact]
    public async Task SafeCleanupEstimate_DoesNotDeleteAnything()
    {
        var paths = AppDataPaths.Create();
        var logger = new JsonlLogger(paths.LogFile);
        var cleanup = new CleanupService(logger);

        var before = Directory.GetDirectories(Path.GetTempPath()).Length;
        var sentinel = Path.Combine(Path.GetTempPath(), "WinTune-Sentinel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sentinel);
        var sentinelFile = Path.Combine(sentinel, "keep.txt");
        File.WriteAllText(sentinelFile, "must survive estimate");
        try
        {
            var estimate = await cleanup.EstimateSafeAsync(CancellationToken.None);

            Assert.NotNull(estimate);
            Assert.True(Directory.Exists(sentinel), "Estimate must not delete directories.");
            Assert.True(File.Exists(sentinelFile), "Estimate must not delete files.");
            Assert.Equal("must survive estimate", File.ReadAllText(sentinelFile));
            Assert.True(before > 0);
        }
        finally
        {
            Directory.Delete(sentinel, recursive: true);
        }
    }
}
