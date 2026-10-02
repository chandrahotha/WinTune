using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class SafetyService
{
    private readonly JsonlLogger _logger;
    private readonly PowerShellRunner _ps;

    public SafetyService(JsonlLogger logger, PowerShellRunner ps) => (_logger, _ps) = (logger, ps);

    /// <summary>
    /// Best-effort restore point. Windows policy frequently prevents <c>Checkpoint-Computer</c>, so a
    /// failure is an expected operational condition rather than an error. When <paramref name="ctx"/> is
    /// supplied the outcome is recorded in the operation's own report, so the user can see whether the
    /// safety net existed for that specific operation.
    /// </summary>
    public async Task<bool> TryCreateRestorePointAsync(string description, CancellationToken ct = default, OperationContext? ctx = null)
    {
        try
        {
            var script = $"try {{ Checkpoint-Computer -Description '{EscapePsString(description)}' -RestorePointType 'MODIFY_SETTINGS' -ErrorAction Stop; Write-Output 'CREATED' }} catch {{ Write-Error $_.Exception.Message; exit 1 }}";
            var result = await _ps.RunAsync(script, true, ct, TimeSpan.FromMinutes(2));
            if (result.Success)
            {
                _logger.Info("Restore point requested", new { description });
                ctx?.Log(DiagnosticSeverity.Success, $"Restore point requested before this operation ({description}).");
                return true;
            }
            _logger.Warn("Restore point could not be created", new { description, result.ExitCode, result.StandardError });
            ctx?.Find(DiagnosticSeverity.Warning, "Restore point could not be created",
                string.IsNullOrWhiteSpace(result.StandardError) ? $"Checkpoint-Computer returned exit code {result.ExitCode}." : result.StandardError.Trim(),
                "Windows System Protection may be disabled or restricted by policy. The operation continues because you explicitly approved it, but no system restore point is available for this change.");
            return false;
        }
        catch (OperationCanceledException)
        {
            _logger.Warn("Restore point attempt was cancelled", new { description });
            ctx?.Log(DiagnosticSeverity.Warning, "The restore point request was cancelled. Halting operation.");
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn("Restore point attempt failed", new { description, error = ex.Message });
            ctx?.Find(DiagnosticSeverity.Warning, "Restore point could not be created", ex.Message,
                "Windows System Protection may be disabled or restricted by policy. The operation continues because you explicitly approved it, but no system restore point is available for this change.");
            return false;
        }
    }

    private static string EscapePsString(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}
