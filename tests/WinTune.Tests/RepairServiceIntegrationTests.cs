using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// Drives the real <see cref="RepairService"/> Windows-repair pipeline against a scripted process
/// executor. These are deliberately not parser-only tests: they exercise the orchestration, the verdict
/// interpretation and the post-repair verification so that a regression in the "did the repair actually
/// work" decision is caught without invoking DISM, SFC or any Windows service.
/// </summary>
public sealed class RepairServiceIntegrationTests
{
    private const string HealthyCheckHealth = "No component store corruption detected.\nThe operation completed successfully.";
    private const string HealthyRestoreHealth = "The restore operation completed successfully.";
    private const string HealthySfc = "Windows Resource Protection did not find any integrity violations.";

    [Fact]
    public async Task RepairWindows_HealthyPipeline_ReportsFixedAndVerifiesServices()
    {
        var executor = ForRepair();

        var result = await RunRepairAsync(executor);

        Assert.Equal(OperationResultKind.Fixed, result.Kind);
        Assert.DoesNotContain(result.Findings, f => f.Severity == DiagnosticSeverity.Error);

        // Order matters: health check, then the deeper repair, then the system-file scan.
        var check = executor.IndexOf("DISM.exe", "CheckHealth");
        var restore = executor.IndexOf("DISM.exe", "RestoreHealth");
        var sfc = executor.IndexOf("sfc.exe", "/scannow");
        Assert.True(check >= 0 && restore > check && sfc > restore, $"Unexpected command order: {string.Join(" -> ", executor.Order)}");

        // Elevation is part of correctness: an unelevated DISM or SFC silently reports failure.
        Assert.True(executor.WasRunElevated("DISM.exe", "CheckHealth"));
        Assert.True(executor.WasRunElevated("DISM.exe", "RestoreHealth"));
        Assert.True(executor.WasRunElevated("sfc.exe", "/scannow"));
    }

    [Fact]
    public async Task RepairWindows_AttemptsRestorePointBeforeItChangesAnything()
    {
        var executor = ForRepair();

        var result = await RunRepairAsync(executor);

        var restorePoint = executor.IndexOf("powershell.exe", "Checkpoint-Computer");
        Assert.True(restorePoint >= 0, "A restore point should be attempted.");
        Assert.True(executor.WasRunElevated("powershell.exe", "Checkpoint-Computer"));
        Assert.Equal(0, restorePoint);
        Assert.Contains(result.Events, e => e.Message.Contains("Restore point", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RepairWindows_RestorePointFailure_DoesNotBlockTheRepair()
    {
        // Windows policy commonly prevents Checkpoint-Computer; the repair must still proceed.
        var executor = ForRepair(restorePointSucceeds: false);

        var result = await RunRepairAsync(executor);

        Assert.Equal(1, executor.CountOf("DISM.exe", "RestoreHealth"));
        Assert.Equal(OperationResultKind.Fixed, result.Kind);
    }

    [Fact]
    public async Task RepairWindows_SfcReportsUnfixedCorruption_IsNotSuccessDespiteExitCodeZero()
    {
        // The core of the batch-5 fix: SFC's exit code is not a success signal.
        var executor = ForRepair(
            sfc: "Windows Resource Protection found corrupt files but was unable to fix some of them.",
            sfcExit: 0);

        var result = await RunRepairAsync(executor);

        Assert.NotEqual(OperationResultKind.Fixed, result.Kind);
        Assert.Contains(result.Findings, f => f.Severity == DiagnosticSeverity.Error
            && f.Title.Contains("SFC could not repair some protected system files", StringComparison.Ordinal));
        Assert.Contains(result.Findings, f => !string.IsNullOrWhiteSpace(f.Recommendation));
    }

    [Fact]
    public async Task RepairWindows_SfcCouldNotRun_ExplainsElevationAndServicingConflict()
    {
        var executor = ForRepair(
            sfc: "Windows Resource Protection could not perform the requested operation.",
            sfcExit: 1);

        var result = await RunRepairAsync(executor);

        Assert.NotEqual(OperationResultKind.Fixed, result.Kind);
        Assert.Contains(result.Findings, f => f.Severity == DiagnosticSeverity.Warning
            && f.Title.Contains("SFC could not perform the requested operation", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RepairWindows_SfcRecognizedRepair_ReportsSuccessWithoutErrorFindings()
    {
        var executor = ForRepair(sfc: "Windows Resource Protection found corrupt files and successfully repaired them.");

        var result = await RunRepairAsync(executor);

        Assert.Equal(OperationResultKind.Fixed, result.Kind);
        Assert.DoesNotContain(result.Findings, f => f.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task RepairWindows_LocalizedSfcOutput_FallsBackToExitCode()
    {
        // Non-English Windows output cannot be parsed, so the exit code is the only signal available.
        const string german = "Der Windows-Ressourcenschutz hat keine Integritätsverletzungen gefunden.";

        var success = await RunRepairAsync(ForRepair(sfc: german, sfcExit: 0));
        Assert.Equal(OperationResultKind.Fixed, success.Kind);
        Assert.Contains(success.Findings, f => f.Title.Contains("could not be determined from its output", StringComparison.Ordinal));

        var failure = await RunRepairAsync(ForRepair(sfc: german, sfcExit: 1));
        Assert.NotEqual(OperationResultKind.Fixed, failure.Kind);
    }

    [Fact]
    public async Task RepairWindows_DismRestoreHealthFailure_ReportsUserActionRequired()
    {
        var executor = ForRepair(restoreHealth: "Error: 0x800f081f", restoreHealthExit: 3);

        var result = await RunRepairAsync(executor);

        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        Assert.Contains(result.Findings, f => f.Severity == DiagnosticSeverity.Error
            && f.Title.Contains("DISM RestoreHealth failed", StringComparison.Ordinal));
        Assert.Contains(result.Findings, f => f.Detail.Contains("0x800f081f", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RepairWindows_CheckHealthFlagsCorruption_RecordsWarningButStillRunsRestoreHealth()
    {
        var executor = ForRepair(checkHealth: "The component store is repairable.\nThe operation completed successfully.");

        var result = await RunRepairAsync(executor);

        Assert.Contains(result.Findings, f => f.Severity == DiagnosticSeverity.Warning
            && f.Title.Contains("corruption was flagged before repair", StringComparison.Ordinal));
        Assert.Equal(1, executor.CountOf("DISM.exe", "RestoreHealth"));
        Assert.Equal(OperationResultKind.Fixed, result.Kind);
    }

    [Fact]
    public async Task RepairWindows_CheckHealthFailedToRun_WarnsAndContinues()
    {
        // A failed /CheckHealth is not authoritative, so the repair must not stop.
        var executor = ForRepair(checkHealth: "Error: 87", checkHealthExit: 87);

        var result = await RunRepairAsync(executor);

        Assert.Contains(result.Findings, f => f.Severity == DiagnosticSeverity.Warning
            && f.Title.Contains("health check did not complete", StringComparison.Ordinal));
        Assert.Equal(1, executor.CountOf("DISM.exe", "RestoreHealth"));
        Assert.Equal(1, executor.CountOf("sfc.exe", "/scannow"));
    }

    [Fact]
    public async Task RepairWindows_ServiceVerificationFails_DoesNotReportFixed()
    {
        // Trusting the start exit code is the bug class; verification reads real state instead.
        var executor = ForRepair(coreServicesAfterRepair: [("wuauserv", "Running"), ("bits", "Stopped"), ("TrustedInstaller", "Running")]);

        var result = await RunRepairAsync(executor);

        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        Assert.Contains(result.Events, e => e.Message.Contains("Could not fully verify", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RepairWindows_MissingServiceStatusAfterRepair_DoesNotReportFixed()
    {
        var executor = ForRepair(coreServicesAfterRepair: []);

        var result = await RunRepairAsync(executor);

        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        Assert.Contains(result.Events, e => e.Message.Contains("No service status rows were returned", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RepairWindows_TriesToStartCoreServicesElevated()
    {
        var executor = ForRepair();

        await RunRepairAsync(executor);

        Assert.True(executor.WasRunElevated("powershell.exe", "Start-Service"));
    }

    [Fact]
    public async Task RepairWindows_RestorePointBlockedByPolicy_AppearsInTheOperationReport()
    {
        // Previously the restore-point outcome only reached the JSONL log, so the user-facing report
        // implied a safety net that may not have existed.
        var executor = ForRepair(restorePointSucceeds: false);

        var result = await RunRepairAsync(executor);

        Assert.Contains(result.Findings, f => f.Severity == DiagnosticSeverity.Warning
            && f.Title.Contains("Restore point could not be created", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(f.Recommendation));
    }

    private static async Task<OperationResult> RunRepairAsync(ScriptedProcessExecutor executor)
    {
        var logger = TestLog.Create();
        var ps = new PowerShellRunner(executor);
        var repair = new RepairService(logger, executor, ps, new SafetyService(logger, ps));
        var ctx = new OperationContext("Windows repair integration test", logger);
        return await repair.RepairWindowsAsync(ctx, CancellationToken.None);
    }

    private static ScriptedProcessExecutor ForRepair(
        string checkHealth = HealthyCheckHealth,
        int checkHealthExit = 0,
        string restoreHealth = HealthyRestoreHealth,
        int restoreHealthExit = 0,
        string sfc = HealthySfc,
        int sfcExit = 0,
        bool restorePointSucceeds = true,
        (string Name, string Status)[]? coreServicesAfterRepair = null)
    {
        var after = coreServicesAfterRepair
            ?? [("wuauserv", "Running"), ("bits", "Running"), ("TrustedInstaller", "Running")];

        return new ScriptedProcessExecutor((file, script) =>
        {
            if (file.Equals("DISM.exe", StringComparison.OrdinalIgnoreCase))
            {
                var isCheck = script.Contains("CheckHealth", StringComparison.OrdinalIgnoreCase);
                var text = isCheck ? checkHealth : restoreHealth;
                var exit = isCheck ? checkHealthExit : restoreHealthExit;
                return exit == 0
                    ? new ProcessResult(0, text, string.Empty, TimeSpan.Zero)
                    : new ProcessResult(exit, text, text, TimeSpan.Zero);
            }

            if (file.Equals("sfc.exe", StringComparison.OrdinalIgnoreCase))
                return sfcExit == 0
                    ? new ProcessResult(0, sfc, string.Empty, TimeSpan.Zero)
                    : new ProcessResult(sfcExit, sfc, sfc, TimeSpan.Zero);

            if (script.Contains("Checkpoint-Computer", StringComparison.OrdinalIgnoreCase))
                return restorePointSucceeds
                    ? new ProcessResult(0, "CREATED", string.Empty, TimeSpan.Zero)
                    : new ProcessResult(1, string.Empty, "Restore point creation is disabled by policy.", TimeSpan.Zero);

            // StartServicesScript also contains Get-Service, so it has to be matched first.
            if (script.Contains("Start-Service", StringComparison.OrdinalIgnoreCase))
                return new ProcessResult(0, "SERVICES-STARTED", string.Empty, TimeSpan.Zero);

            if (script.Contains("Get-Service", StringComparison.OrdinalIgnoreCase))
                return new ProcessResult(0, ServiceStatusJson.Minimal(after), string.Empty, TimeSpan.Zero);

            return new ProcessResult(0, string.Empty, string.Empty, TimeSpan.Zero);
        });
    }
}

/// <summary>Creates an isolated JSONL logger per test so assertions never depend on a shared log file.</summary>
internal static class TestLog
{
    internal static JsonlLogger Create()
    {
        var directory = Path.Combine(Path.GetTempPath(), "WinTune-Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return new JsonlLogger(Path.Combine(directory, "wintune.jsonl"));
    }
}
