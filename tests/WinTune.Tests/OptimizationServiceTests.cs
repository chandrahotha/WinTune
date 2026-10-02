using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public sealed class OptimizationServiceTests
{
    private static string[] FixedDrives() =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name.TrimEnd('\\')).ToArray();

    [Fact]
    public async Task Optimize_AllSucceed_IsCompletedInASingleElevatedRequest()
    {
        if (FixedDrives().Length == 0) return;
        var executor = OptimizeExecutor();
        var service = new OptimizationService(executor);

        var result = await service.OptimizeAsync(NewContext());

        Assert.Equal(OperationResultKind.Completed, result.Kind);
        Assert.Empty(result.Findings);

        // Analyze-then-optimize used to be two elevated calls per drive, so this is the UAC-prompt fix.
        var elevatedCalls = executor.Invocations.Where(i => i.RunAsAdmin).ToArray();
        var elevated = Assert.Single(elevatedCalls);
        Assert.Equal("powershell.exe", elevated.FileName);
        Assert.Contains("defrag.exe", elevated.Script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Optimize_AnalysisFails_IsUserActionRequiredWithoutOptimizing()
    {
        if (FixedDrives().Length == 0) return;
        var executor = OptimizeExecutor(analyzeExit: 1);
        var service = new OptimizationService(executor);

        var result = await service.OptimizeAsync(NewContext());

        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        Assert.Contains(result.Findings, f => f.Title.Contains("could not be analyzed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Optimize_OptimizeFails_IsUserActionRequired()
    {
        if (FixedDrives().Length == 0) return;
        var executor = OptimizeExecutor(optimizeExit: 1);
        var service = new OptimizationService(executor);

        var result = await service.OptimizeAsync(NewContext());

        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        Assert.Contains(result.Findings, f => f.Title.Contains("could not be optimized", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Optimize_NoMarkersReturned_IsNotReportedAsSuccess()
    {
        if (FixedDrives().Length == 0) return;
        // A batch that produced no markers must fail closed rather than look like a clean pass.
        var executor = new ScriptedProcessExecutor((_, _) => ScriptedProcessExecutor.Ok("defrag produced no markers"));
        var service = new OptimizationService(executor);

        var result = await service.OptimizeAsync(NewContext());

        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        Assert.Contains(result.Findings, f => f.Title.Contains("could not be analyzed", StringComparison.Ordinal));
    }

    [Fact]
    public void OptimizeDrivesScript_AnalyzesBeforeOptimizingAndSkipsOptimizationWhenAnalysisFails()
    {
        var script = OptimizationService.OptimizeDrivesScript(["C:", "D:"]);

        Assert.Contains("'C:'", script, StringComparison.Ordinal);
        Assert.Contains("'D:'", script, StringComparison.Ordinal);
        Assert.Contains("if($analysisCode -eq 0)", script, StringComparison.Ordinal);
        // The script concatenates the drive at run time, so the script text carries the marker prefix.
        Assert.Contains(OptimizationService.AnalyzeExitPrefix, script, StringComparison.Ordinal);
        Assert.Contains(OptimizationService.OptimizeExitPrefix, script, StringComparison.Ordinal);
        Assert.True(script.IndexOf("/A", StringComparison.Ordinal) < script.IndexOf("/O", StringComparison.Ordinal));
    }

    /// <summary>Emits the per-drive marker output the elevated batch is expected to produce.</summary>
    private static ScriptedProcessExecutor OptimizeExecutor(int analyzeExit = 0, int optimizeExit = 0)
    {
        var output = string.Concat(FixedDrives().Select(drive =>
            $"defrag output for {drive}{Environment.NewLine}" +
            $"{OptimizationService.AnalyzeExitMarker(drive)}{analyzeExit}{Environment.NewLine}" +
            (analyzeExit == 0 ? $"{OptimizationService.OptimizeExitMarker(drive)}{optimizeExit}{Environment.NewLine}" : string.Empty)));
        return new ScriptedProcessExecutor((_, _) => ScriptedProcessExecutor.Ok(output));
    }

    private static OperationContext NewContext()
    {
        var logger = new JsonlLogger(Path.Combine(Path.GetTempPath(), $"wintune-test-opt-{Guid.NewGuid():N}.jsonl"));
        return new OperationContext("drive optimization", logger);
    }
}
