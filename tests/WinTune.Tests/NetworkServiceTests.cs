using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public sealed class NetworkServiceTests
{
    [Fact]
    public async Task DiagnoseAsync_AlwaysProducesAResultWithEvents()
    {
        var log = Path.Combine(Path.GetTempPath(), "WinTune-Network-Test-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var logger = new JsonlLogger(log);
            var network = new NetworkService(logger, new ProcessRunner(logger));
            var ctx = new OperationContext("Network diagnose test", logger);

            var result = await network.DiagnoseAsync(ctx);

            Assert.NotEmpty(result.Events);
            Assert.False(string.IsNullOrWhiteSpace(result.Summary));
            Assert.True(result.Kind is OperationResultKind.Information or OperationResultKind.UserActionRequired or OperationResultKind.Completed,
                $"Unexpected result kind: {result.Kind}");
        }
        finally
        {
            try { if (File.Exists(log)) File.Delete(log); } catch { }
        }
    }

    [Fact]
    public void InternetRepairScript_BatchesFlushAndRenewIntoOneElevatedStep()
    {
        var script = NetworkService.InternetRepairScript();

        // Two separate ipconfig processes used to mean two UAC prompts for one "Fix Internet".
        Assert.Contains("ipconfig.exe /flushdns", script, StringComparison.Ordinal);
        Assert.Contains("ipconfig.exe /renew", script, StringComparison.Ordinal);
        Assert.Contains(NetworkService.FlushExitMarker, script, StringComparison.Ordinal);
        Assert.Contains(NetworkService.RenewExitMarker, script, StringComparison.Ordinal);
        Assert.True(script.IndexOf("/flushdns", StringComparison.Ordinal) < script.IndexOf("/renew", StringComparison.Ordinal));
    }

    [Fact]
    public void DeepResetScript_BatchesBothResetsIntoOneElevatedStep()
    {
        var script = NetworkService.DeepResetScript();

        Assert.Contains("netsh.exe winsock reset", script, StringComparison.Ordinal);
        Assert.Contains("netsh.exe int ip reset", script, StringComparison.Ordinal);
        Assert.Contains(NetworkService.WinsockExitMarker, script, StringComparison.Ordinal);
        Assert.Contains(NetworkService.IpResetExitMarker, script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeepResetAsync_UsesOneElevatedRequestAndFailsWhenAMarkerReportsFailure()
    {
        var executor = new ScriptedProcessExecutor((_, _) =>
            ScriptedProcessExecutor.Ok($"{NetworkService.WinsockExitMarker}0{Environment.NewLine}{NetworkService.IpResetExitMarker}5"));
        var network = new NetworkService(TestLog.Create(), executor);
        var ctx = new OperationContext("Network reset test", TestLog.Create());

        var result = await network.DeepResetAsync(ctx);

        var elevatedCalls = executor.Invocations.Where(i => i.RunAsAdmin).ToArray();
        var elevated = Assert.Single(elevatedCalls);
        Assert.Equal("powershell.exe", elevated.FileName);
        // A non-zero TCP/IP reset must not be reported as a completed reset that only needs a reboot.
        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.False(result.RebootRequired);
    }

    [Fact]
    public async Task DeepResetAsync_WhenSuccessful_RecordsRebootRequiredFindingAndSetsRebootRequired()
    {
        var executor = new ScriptedProcessExecutor((_, _) =>
            ScriptedProcessExecutor.Ok($"{NetworkService.WinsockExitMarker}0{Environment.NewLine}{NetworkService.IpResetExitMarker}0"));
        var network = new NetworkService(TestLog.Create(), executor);
        var ctx = new OperationContext("Network reset test", TestLog.Create());

        var result = await network.DeepResetAsync(ctx);

        Assert.Equal(OperationResultKind.Completed, result.Kind);
        Assert.True(result.RebootRequired);
        Assert.Contains(ctx.Findings, f => f.Title.Contains("Windows Restart Required", StringComparison.Ordinal));
    }
}
