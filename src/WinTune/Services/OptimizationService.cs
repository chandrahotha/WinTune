using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class OptimizationService
{
    private readonly PowerShellRunner _ps;
    public OptimizationService(IProcessExecutor processes) => _ps = new PowerShellRunner(processes);

    public async Task<OperationResult> OptimizeAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name.TrimEnd('\\')).ToArray();
        if (drives.Length == 0) return ctx.Complete(OperationResultKind.Information, "No ready fixed drives were found.");
        ctx.Log(DiagnosticSeverity.Info, "Windows drive optimization is non-transactional: restore points cannot roll back defragmentation, so WinTune does not create one before optimizing.");
        foreach (var drive in drives)
        {
            ctx.Log(DiagnosticSeverity.Info, $"Pre-flight: Drive {drive} queued for analysis and media-aware optimization.");
        }
        // Analyze-then-optimize used to be two elevated calls per drive (two UAC prompts per drive). The
        // whole pass now runs inside one elevated session, so it costs one approval regardless of drive count.
        ctx.Log(DiagnosticSeverity.Info, "All drives are analyzed and optimized inside one elevated session, so this pass costs one administrator approval rather than two per drive.");

        ctx.Step($"Analyze and optimize {drives.Length} fixed drive(s) (one administrator approval)");
        var run = await _ps.RunAsync(OptimizeDrivesScript(drives), true, ct, TimeSpan.FromMinutes(10 + (30 * drives.Length)));

        var detail = string.Join(Environment.NewLine, run.StandardOutput
            .Split('\n')
            .Select(line => line.TrimEnd())
            .Where(line => line.Length > 0 && !line.TrimStart().StartsWith(MarkerReader.Prefix, StringComparison.Ordinal)));
        if (detail.Length > 0) ctx.Log(DiagnosticSeverity.Info, detail);

        // Verification comes from the per-drive exit codes the elevated script reported, not from one
        // aggregate exit code that cannot say which drive failed.
        var failed = new List<string>();
        foreach (var drive in drives)
        {
            ct.ThrowIfCancellationRequested();
            var analysisExit = MarkerReader.ReadInt(run.StandardOutput, AnalyzeExitMarker(drive));
            var optimizeExit = MarkerReader.ReadInt(run.StandardOutput, OptimizeExitMarker(drive));
            if (analysisExit != 0)
            {
                failed.Add(drive);
                ctx.Find(DiagnosticSeverity.Warning, $"Drive {drive} could not be analyzed", $"defrag /A exited with code {analysisExit}.", "Check the drive status in Disk Management and run the optimization again.");
                continue;
            }
            ctx.Log(DiagnosticSeverity.Info, $"Drive {drive} analysis completed.");
            if (optimizeExit != 0)
            {
                failed.Add(drive);
                ctx.Find(DiagnosticSeverity.Warning, $"Drive {drive} could not be optimized", $"defrag /O exited with code {optimizeExit}.", "Make sure no other maintenance is active on the drive, then run the optimization again.");
            }
            else
            {
                ctx.Log(DiagnosticSeverity.Success, $"Drive {drive} optimized successfully.");
            }
        }
        if (failed.Count > 0)
            return ctx.Complete(OperationResultKind.UserActionRequired, $"{failed.Count} of {drives.Length} drives could not be optimized: {string.Join(", ", failed)}.");
        return ctx.Complete(OperationResultKind.Completed, "Windows media-aware drive optimization pass completed. All drives were optimized successfully.");
    }

    internal static string AnalyzeExitMarker(string drive) => AnalyzeExitPrefix + drive + "=";

    internal static string OptimizeExitMarker(string drive) => OptimizeExitPrefix + drive + "=";

    /// <summary>
    /// Marker prefixes without the drive. The elevated script builds the full marker by concatenating the
    /// drive at run time, so the script text contains the prefix rather than a per-drive literal.
    /// </summary>
    internal const string AnalyzeExitPrefix = MarkerReader.Prefix + "ANALYZE-EXIT=";

    internal const string OptimizeExitPrefix = MarkerReader.Prefix + "OPTIMIZE-EXIT=";

    /// <summary>
    /// Analyzes and then optimizes every fixed drive inside one elevated PowerShell session. A drive is
    /// only optimized when its analysis reported success, and each result is emitted as a marker so the
    /// caller can still attribute failures to an individual drive. Internal so tests can assert the
    /// ordering and marker contract without running defrag.
    /// </summary>
    internal static string OptimizeDrivesScript(IEnumerable<string> drives)
    {
        var list = string.Join(",", drives.Select(d => $"'{d}'"));
        return $$"""
            $ErrorActionPreference='Continue';
            foreach($drive in @({{list}})){
              try {
                $LASTEXITCODE=-1; $analysis = & defrag.exe $drive /A /V 2>&1 | Out-String; $analysisCode = $LASTEXITCODE; Write-Output $analysis; Write-Output ('WINTUNE-ANALYZE-EXIT=' + $drive + '=' + $analysisCode);
                if($analysisCode -eq 0){
                  $LASTEXITCODE=-1; $optimize = & defrag.exe $drive /O /U /V 2>&1 | Out-String; $optimizeCode = $LASTEXITCODE; Write-Output $optimize; Write-Output ('WINTUNE-OPTIMIZE-EXIT=' + $drive + '=' + $optimizeCode);
                }
              } catch {
                Write-Output ('WINTUNE-OPTIMIZE-WARN=' + $drive + '=' + $_.Exception.Message);
                Write-Output ('WINTUNE-ANALYZE-EXIT=' + $drive + '=-1');
              }
            }
            """;
    }
}
