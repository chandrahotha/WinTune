using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public class PeripheralRepairServiceTests
{
    [Fact]
    public void ClearQueuedSpoolFiles_RemovesOnlyQueuedSpoolFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "WinTune-Spool-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var spl = Path.Combine(dir, "job1.spl");
            var shd = Path.Combine(dir, "job1.shd");
            var other = Path.Combine(dir, "keep.txt");
            File.WriteAllText(spl, new string('x', 1024));
            File.WriteAllText(shd, "shd");
            File.WriteAllText(other, "keep");

            var cleared = PeripheralRepairService.ClearQueuedSpoolFiles(dir);

            Assert.True(cleared >= 1024);
            Assert.False(File.Exists(spl));
            Assert.False(File.Exists(shd));
            Assert.True(File.Exists(other));
            Assert.False(PeripheralRepairService.HasQueuedSpoolFiles(dir));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ClearQueuedSpoolFiles_MissingDirectory_ReturnsZero()
    {
        var missing = Path.Combine(Path.GetTempPath(), "WinTune-Missing-" + Guid.NewGuid().ToString("N"));

        Assert.Equal(0, PeripheralRepairService.ClearQueuedSpoolFiles(missing));
        Assert.False(PeripheralRepairService.HasQueuedSpoolFiles(missing));
    }

    // ---- Repair flow: the outcome must be read back from real service state, not from `net start` ----

    private static readonly (string Name, string Status)[] BothStopped =
        [("AudioEndpointBuilder", "Stopped"), ("Audiosrv", "Stopped")];

    private static readonly (string Name, string Status)[] BothRunning =
        [("AudioEndpointBuilder", "Running"), ("Audiosrv", "Running")];

    [Fact]
    public async Task RepairAudio_ServicesRunningAfterRestart_ReportsFixed()
    {
        var executor = ForPeripheralRepair(BothStopped, BothRunning);

        var result = await RunAudioAsync(executor);

        Assert.Equal(OperationResultKind.Fixed, result.Kind);
        Assert.DoesNotContain(result.Findings, f => f.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task RepairAudio_RestartsTheWholeAreaInOneElevatedRequest()
    {
        var executor = ForPeripheralRepair(BothStopped, BothRunning);

        await RunAudioAsync(executor);

        // Four net.exe calls (two per service) used to mean four UAC prompts for one area repair.
        var elevated = executor.Invocations.Where(i => i.RunAsAdmin).ToArray();
        var restart = Assert.Single(elevated);
        Assert.Equal("powershell.exe", restart.FileName);
        Assert.Contains("'AudioEndpointBuilder'", restart.Script, StringComparison.Ordinal);
        Assert.Contains("'Audiosrv'", restart.Script, StringComparison.Ordinal);

        // Every stop happens before any start, which is what the old stop/start-per-service loop got wrong.
        var lastStop = restart.Script.LastIndexOf("Stop-Service", StringComparison.Ordinal);
        var firstStart = restart.Script.IndexOf("Start-Service", StringComparison.Ordinal);
        Assert.True(lastStop >= 0 && firstStart > lastStop, "All stops must run before the first start.");
    }

    [Fact]
    public async Task RepairAudio_ServiceStillStoppedAfterRestart_ReportsUserActionRequired()
    {
        // The start call reports success in this scenario; only re-reading real state reveals the truth.
        var executor = ForPeripheralRepair(BothStopped, BothStopped);

        var result = await RunAudioAsync(executor);

        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        Assert.Contains(result.Findings, f => f.Severity == DiagnosticSeverity.Error
            && f.Title.Contains("Audio services are not running after repair", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RepairAudio_ServiceStateUnreadableAfterRestart_DoesNotClaimSuccess()
    {
        var executor = ForPeripheralRepair(BothStopped, []);

        var result = await RunAudioAsync(executor);

        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        Assert.Contains(result.Findings, f => f.Title.Contains("service state could not be verified", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RepairAudio_ServiceMissingBeforeRepair_IsReportedAsAFinding()
    {
        var executor = ForPeripheralRepair([("AudioEndpointBuilder", "Stopped")], BothRunning);

        var result = await RunAudioAsync(executor);

        Assert.Contains(result.Findings, f => f.Title.Contains("Windows Audio was not found", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RepairAudio_StopFailureMarker_IsSurfacedWithoutChangingTheVerifiedVerdict()
    {
        // A service that was already stopped makes Stop-Service fail inside the elevated script. That is an
        // expected condition, so it is logged, and the re-read service state still decides the outcome.
        var executor = ForPeripheralRepair(BothStopped, BothRunning, restartOutput: "WINTUNE-STOP-FAILED=Audiosrv");

        var result = await RunAudioAsync(executor);

        Assert.Equal(1, executor.CountOf("powershell.exe", "Stop-Service"));
        Assert.Contains(result.Events, e => e.Message.Contains("stop did not succeed inside the elevated restart", StringComparison.Ordinal));
        Assert.Equal(OperationResultKind.Fixed, result.Kind);
    }

    [Fact]
    public void RestartServicesScript_StopsEverythingBeforeStartingAnythingAndReportsFailures()
    {
        var script = PeripheralRepairService.RestartServicesScript(["Audiosrv", "AudioEndpointBuilder"]);

        Assert.True(script.LastIndexOf("Stop-Service", StringComparison.Ordinal) < script.IndexOf("Start-Service", StringComparison.Ordinal));
        Assert.Contains("'Audiosrv'", script, StringComparison.Ordinal);
        Assert.Contains("'AudioEndpointBuilder'", script, StringComparison.Ordinal);
        Assert.Contains(PeripheralRepairService.StopFailedMarker, script, StringComparison.Ordinal);
        Assert.Contains(PeripheralRepairService.StartFailedMarker, script, StringComparison.Ordinal);
        // The script must not query service state; only the post-repair verification may decide the verdict.
        Assert.DoesNotContain("Get-Service", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseRestartFailures_SeparatesStopFromStartFailures()
    {
        var failures = PeripheralRepairService.ParseRestartFailures(
            "noise\nWINTUNE-STOP-FAILED=Audiosrv\nWINTUNE-START-FAILED=bthserv\nmore noise");

        Assert.Equal(2, failures.Count);
        Assert.False(failures[0].Starting);
        Assert.Equal("Audiosrv", failures[0].Service);
        Assert.True(failures[1].Starting);
        Assert.Equal("bthserv", failures[1].Service);
    }

    [Fact]
    public void RepairPrinterScript_BatchesStopPurgeAndStartIntoSingleElevatedScript()
    {
        var script = PeripheralRepairService.RepairPrinterScript();

        Assert.Contains("net.exe stop spooler", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"System32\spool\PRINTERS", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"Remove-Item", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"net.exe start spooler", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(PeripheralRepairService.SpoolStopMarker, script, StringComparison.Ordinal);
        Assert.Contains(PeripheralRepairService.SpoolClearedMarker, script, StringComparison.Ordinal);
        Assert.Contains(PeripheralRepairService.SpoolStartMarker, script, StringComparison.Ordinal);

        var stopIdx = script.IndexOf("net.exe stop spooler", StringComparison.OrdinalIgnoreCase);
        var purgeIdx = script.IndexOf("PRINTERS", StringComparison.OrdinalIgnoreCase);
        var startIdx = script.IndexOf("net.exe start spooler", StringComparison.OrdinalIgnoreCase);

        Assert.True(stopIdx < purgeIdx, "Stop must occur before purge.");
        Assert.True(purgeIdx < startIdx, "Purge must occur before start.");
    }

    [Fact]
    public async Task RepairPrinterAsync_ServicesRunningAndQueueCleared_ReportsFixed()
    {
        var getServiceCalls = 0;
        var executor = new ScriptedProcessExecutor((_, script) =>
        {
            if (script.Contains("Get-Service", StringComparison.OrdinalIgnoreCase))
            {
                getServiceCalls++;
                var snapshot = getServiceCalls == 1
                    ? new[] { ("Spooler", "Stopped") }
                    : new[] { ("Spooler", "Running") };
                return ScriptedProcessExecutor.Ok(ServiceStatusJson.For(snapshot));
            }

            if (script.Contains("net.exe stop spooler", StringComparison.OrdinalIgnoreCase))
            {
                return ScriptedProcessExecutor.Ok("WINTUNE-SPOOL-STOP-EXIT=0\nWINTUNE-SPOOL-CLEARED-BYTES=4096\nWINTUNE-SPOOL-START-EXIT=0");
            }

            return ScriptedProcessExecutor.Ok();
        });

        var logger = TestLog.Create();
        var ps = new PowerShellRunner(executor);
        var service = new PeripheralRepairService(ps, executor);
        var ctx = new OperationContext("Printer repair test", logger);

        var result = await service.RepairPrinterAsync(ctx, CancellationToken.None);

        Assert.Equal(OperationResultKind.Fixed, result.Kind);
        var elevated = executor.Invocations.Where(i => i.RunAsAdmin).ToArray();
        var printCall = Assert.Single(elevated);
        Assert.Contains("net.exe stop spooler", printCall.Script, StringComparison.OrdinalIgnoreCase);
    }

    private static Task<OperationResult> RunAudioAsync(ScriptedProcessExecutor executor)
    {
        var (service, ctx) = BuildPeripheralService(executor);
        return service.RepairAudioAsync(ctx, CancellationToken.None);
    }

    private static (PeripheralRepairService Service, OperationContext Ctx) BuildPeripheralService(ScriptedProcessExecutor executor)
    {
        var logger = TestLog.Create();
        var ps = new PowerShellRunner(executor);
        var service = new PeripheralRepairService(ps, executor);
        var ctx = new OperationContext("Audio repair test", logger);
        return (service, ctx);
    }

    private static ScriptedProcessExecutor ForPeripheralRepair(
        (string Name, string Status)[] before,
        (string Name, string Status)[] after,
        string restartOutput = "")
    {
        var getServiceCalls = 0;
        return new ScriptedProcessExecutor((_, script) =>
        {
            if (script.Contains("Get-Service", StringComparison.OrdinalIgnoreCase))
            {
                getServiceCalls++;
                var snapshot = getServiceCalls == 1 ? before : after;
                if (snapshot.Length == 0) return ScriptedProcessExecutor.Ok("[]");
                return ScriptedProcessExecutor.Ok(ServiceStatusJson.For(snapshot));
            }

            // The batched restart is a single elevated PowerShell call covering the whole area.
            if (script.Contains("Stop-Service", StringComparison.OrdinalIgnoreCase))
                return ScriptedProcessExecutor.Ok(restartOutput);

            return ScriptedProcessExecutor.Ok();
        });
    }
}
