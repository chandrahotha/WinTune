using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class RepairService
{
    private readonly JsonlLogger _logger;
    private readonly IProcessExecutor _processes;
    private readonly PowerShellRunner _ps;
    private readonly SafetyService _safety;

    public RepairService(JsonlLogger logger, IProcessExecutor processes, PowerShellRunner ps, SafetyService safety)
        => (_logger, _processes, _ps, _safety) = (logger, processes, ps, safety);

    public async Task<OperationResult> RepairWindowsAsync(OperationContext ctx, CancellationToken ct = default)
    {
        await _safety.TryCreateRestorePointAsync("WinTune Windows Repair", ct, ctx);
        ctx.Step("Check Windows component store");
        var check = await _processes.RunAsync("DISM.exe", "/Online /Cleanup-Image /CheckHealth", true, ct, TimeSpan.FromMinutes(5));
        var checkText = CombineOutput(check);
        ctx.Log(check.Success ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning, $"DISM CheckHealth exit code: {check.ExitCode}");
        // The /CheckHealth verdict is acted on here instead of only being written to the log.
        if (!check.Success)
            ctx.Find(DiagnosticSeverity.Warning, "Windows component-store health check did not complete", FirstMeaningfulLine(checkText), "Review %WINDIR%\\Logs\\DISM\\dism.log. The repair continues because /CheckHealth is not authoritative.");
        else if (IndicatesComponentStoreCorruption(checkText))
            ctx.Find(DiagnosticSeverity.Warning, "Windows component-store corruption was flagged before repair", FirstMeaningfulLine(checkText), "The deeper /RestoreHealth pass runs next and replaces damaged components.");
        else
            ctx.Log(DiagnosticSeverity.Success, "/CheckHealth did not flag component-store corruption. /RestoreHealth still runs because /CheckHealth cannot detect every kind of damage.");
        ctx.Step("Repair Windows component store");
        var dism = await _processes.RunAsync("DISM.exe", "/Online /Cleanup-Image /RestoreHealth", true, ct, TimeSpan.FromMinutes(45));
        ctx.Log(dism.Success ? DiagnosticSeverity.Success : DiagnosticSeverity.Error, $"DISM RestoreHealth exit code: {dism.ExitCode}");
        if (!dism.Success) ctx.Find(DiagnosticSeverity.Error, "DISM RestoreHealth failed", FirstMeaningfulLine(CombineOutput(dism)), "Review %WINDIR%\\Logs\\DISM\\dism.log and consider a matching repair source.");
        ctx.Step("Scan and repair protected system files");
        var sfc = await _processes.RunAsync("sfc.exe", "/scannow", true, ct, TimeSpan.FromMinutes(45));
        var sfcText = CombineOutput(sfc);
        var sfcVerdict = ParseSfcVerdict(sfcText);
        // An SFC exit code is not a reliable success signal: a repair that worked can still be
        // non-zero. The textual verdict is authoritative when it can be parsed, and the exit code is
        // used only as a fallback for unrecognized (for example localized) output.
        var sfcOk = sfcVerdict switch
        {
            SfcVerdict.NoViolations or SfcVerdict.Repaired => true,
            SfcVerdict.Unrepaired or SfcVerdict.CouldNotRun => false,
            _ => sfc.Success
        };
        ctx.Log(sfcOk ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning, $"SFC exit code: {sfc.ExitCode}; verdict: {sfcVerdict}.");
        switch (sfcVerdict)
        {
            case SfcVerdict.NoViolations:
                ctx.Log(DiagnosticSeverity.Success, "SFC found no integrity violations in protected system files.");
                break;
            case SfcVerdict.Repaired:
                ctx.Log(DiagnosticSeverity.Success, "SFC found corrupt protected system files and repaired them.");
                break;
            case SfcVerdict.Unrepaired:
                ctx.Find(DiagnosticSeverity.Error, "SFC could not repair some protected system files", FirstMeaningfulLine(sfcText), "Review %WINDIR%\\Logs\\CBS\\CBS.log and consider an in-place repair upgrade.");
                break;
            case SfcVerdict.CouldNotRun:
                ctx.Find(DiagnosticSeverity.Warning, "SFC could not perform the requested operation", FirstMeaningfulLine(sfcText), "Run the operation elevated, make sure no other servicing operation is in progress, then retry.");
                break;
            default:
                ctx.Find(DiagnosticSeverity.Warning, "SFC result could not be determined from its output", FirstMeaningfulLine(sfcText), "Review %WINDIR%\\Logs\\CBS\\CBS.log. Output from non-English Windows is not parsed by WinTune, so the exit code was used instead.");
                break;
        }
        ctx.Step("Ensure core Windows services are running");
        await TryStartServicesAsync(["wuauserv", "bits", "TrustedInstaller"], ctx, ct);
        var verify = await VerifyCoreServicesAsync(ctx, ct);
        var ok = dism.Success && sfcOk && verify;
        _logger.Info("Windows repair completed", new { dism = dism.ExitCode, sfc = sfc.ExitCode, sfcVerdict, verify });
        return ctx.Complete(ok ? OperationResultKind.Fixed : OperationResultKind.UserActionRequired, ok ? "Windows component store and protected system files were repaired and key services verified." : "Windows repair was attempted. Review the operation findings and Windows logs.");
    }

    public async Task<OperationResult> RepairWindowsUpdateAsync(OperationContext ctx, CancellationToken ct = default)
    {
        await _safety.TryCreateRestorePointAsync("WinTune Windows Update Repair", ct, ctx);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var softwareDistribution = Path.Combine(windows, "SoftwareDistribution");
        // Older WinTune builds never removed their store backup, so stale .wintune-* siblings can still be
        // sitting next to the store. Prune copies old enough that Windows has certainly rebuilt the store.
        await PruneStaleStoreBackupsAsync(windows, ctx);
        var backup = softwareDistribution + ".wintune-" + DateTime.Now.ToString("yyyyMMddHHmmss");
        var updateServices = new[] { "wuauserv", "bits", "cryptsvc" };
        try
        {
            ctx.Step("Stop Windows Update services and stage the update store backup");
            ctx.Log(DiagnosticSeverity.Info, $"Update-store backup path staged: {backup}");
            var staged = await _ps.RunAsync(StopServicesAndStageScript(softwareDistribution, Path.GetFileName(backup)), true, ct, TimeSpan.FromMinutes(5));
            if (!staged.Success)
            {
                ctx.Log(DiagnosticSeverity.Error, $"Could not stage the Windows Update store backup: {OutputOf(staged)}");
                ctx.Find(DiagnosticSeverity.Error, "Windows Update store backup could not be staged", OutputOf(staged), "Approve the UAC prompt and make sure no other software is servicing Windows, then retry.");
                return ctx.Complete(OperationResultKind.UserActionRequired, "Windows Update repair was not started because the store backup step failed.");
            }
            var storeWasRenamed = Directory.Exists(backup);
            if (storeWasRenamed)
            {
                ctx.Log(DiagnosticSeverity.Info, $"Backup marker: {backup}");
                ctx.Log(DiagnosticSeverity.Success, "Renamed the Windows Update download/store directory. Windows will recreate it.");
            }
            else ctx.Log(DiagnosticSeverity.Info, "The Windows Update store directory was not present; Windows will create it on demand.");

            ctx.Step("Start Windows Update services");
            var started = await _ps.RunAsync(StartServicesScript(updateServices), true, ct, TimeSpan.FromMinutes(5));
            ctx.Log(started.Success ? DiagnosticSeverity.Success : DiagnosticSeverity.Error,
                started.Success ? "Windows Update services were started." : $"Could not start all Windows Update services: {OutputOf(started)}");
            if (!started.Success)
            {
                ctx.Find(DiagnosticSeverity.Warning, "Could not start all Windows Update services", OutputOf(started), "Open Services and review the service state.");
                using var retryCts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                ctx.Log(DiagnosticSeverity.Warning, "Attempting secondary service start (rollback is uncancellable, 5 min max).");
                await TryStartServicesAsync(updateServices, ctx, retryCts.Token);
            }

            var verified = await VerifyUpdateServicesAsync(ctx, ct);
            if (!verified)
                return ctx.Complete(OperationResultKind.UserActionRequired,
                    storeWasRenamed
                        ? $"Windows Update services could not be fully verified after the repair. The previous update store is preserved at {backup} for manual restore."
                        : "Windows Update services could not be fully verified after the repair.");

            // Verified success: the update store has been rebuilt by Windows, so the pre-change
            // backup is removed here to avoid leaving accumulating SoftwareDistribution.wintune-* copies.
            if (storeWasRenamed)
            {
                var removed = await TryRemoveStoreBackupAsync(backup, ctx);
                if (!removed)
                {
                    ctx.Log(DiagnosticSeverity.Warning, $"Temporary update store backup at {backup} could not be automatically deleted; will be cleaned up on next run.");
                }
            }
            return ctx.Complete(OperationResultKind.Fixed, "Windows Update services and store were reset and verification passed.");
        }
        catch (OperationCanceledException)
        {
            // Cancellation must never leave the machine half-modified: if the store was already
            // renamed, roll it back with an independent token so cancellation cannot abort recovery.
            if (Directory.Exists(backup))
            {
                using var rollbackCts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                ctx.Log(DiagnosticSeverity.Warning, "Windows Update repair was cancelled after the store was renamed; attempting rollback (rollback is uncancellable, 5 min max).");
                var restored = await TryRestoreStoreAsync(softwareDistribution, backup, ctx, rollbackCts.Token);
                var restarted = await TryStartServicesAsync(updateServices, ctx, rollbackCts.Token);
                if (!restored || !restarted)
                {
                    ctx.Log(DiagnosticSeverity.Error, $"Automatic rollback during cancellation did not fully succeed. Backup remains at {backup}.");
                }
            }
            else
            {
                ctx.Log(DiagnosticSeverity.Warning, "Windows Update repair was cancelled before the store was changed. No store changes were applied by WinTune.");
            }
            throw;
        }
        catch (Exception ex)
        {
            ctx.Log(DiagnosticSeverity.Error, $"Windows Update store reset failed: {ex.Message}");
            using var rollbackCts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            ctx.Log(DiagnosticSeverity.Warning, "Attempting rollback of Windows Update store (rollback is uncancellable, 5 min max).");
            var restored = await TryRestoreStoreAsync(softwareDistribution, backup, ctx, rollbackCts.Token);
            var restarted = await TryStartServicesAsync(updateServices, ctx, rollbackCts.Token);
            if (!restored || !restarted)
            {
                ctx.Log(DiagnosticSeverity.Error, $"Automatic rollback did not fully succeed. Backup remains at {backup}.");
            }
            return ctx.Complete(OperationResultKind.Failed, "Windows Update repair failed. WinTune attempted to restore the previous store directory.");
        }
    }

    private async Task<bool> VerifyCoreServicesAsync(OperationContext ctx, CancellationToken ct)
    {
        return await VerifyServicesAsync(["wuauserv", "bits", "TrustedInstaller"], "core Windows services", ctx, ct);
    }

    private async Task<bool> VerifyUpdateServicesAsync(OperationContext ctx, CancellationToken ct)
    {
        return await VerifyServicesAsync(["wuauserv", "bits", "cryptsvc"], "Windows Update services", ctx, ct);
    }

    private async Task<bool> VerifyServicesAsync(IReadOnlyList<string> names, string label, OperationContext ctx, CancellationToken ct)
    {
        var escaped = string.Join(",", names.Select(n => $"'{n}'"));
        var script = $"@({escaped}) | ForEach-Object {{ Get-Service -Name $_ -ErrorAction SilentlyContinue | Select-Object Name,@{{N='Status';E={{$_.Status.ToString()}}}},StartType }} | ConvertTo-Json -Compress";
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(30));
        var statuses = ParseServiceStatuses(result.StandardOutput, ctx);
        var ok = result.Success && ServicesRunning(names, statuses);
        ctx.Log(ok ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning, ok ? $"Verified {label} is running." : $"Could not fully verify {label}.");
        ctx.Log(DiagnosticSeverity.Info, statuses.Count == 0 ? "No service status JSON was returned." : string.Join("; ", statuses.Select(s => $"{s.Name}={s.Status}")));
        if (!ok && !string.IsNullOrWhiteSpace(result.StandardOutput)) ctx.Log(DiagnosticSeverity.Info, result.StandardOutput.Trim());
        return ok;
    }

    public static IReadOnlyList<(string Name, string Status)> ParseServiceStatuses(string json, OperationContext? ctx = null)
    {
        var rows = new List<(string Name, string Status)>();
        if (string.IsNullOrWhiteSpace(json)) return rows;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            var elements = root.ValueKind == System.Text.Json.JsonValueKind.Array ? root.EnumerateArray().ToArray() : new[] { root };
            foreach (var element in elements)
            {
                if (element.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                if (!element.TryGetProperty("Name", out var nameProp) || nameProp.ValueKind != System.Text.Json.JsonValueKind.String) continue;
                var status = string.Empty;
                if (element.TryGetProperty("Status", out var statusProp))
                {
                    status = statusProp.ValueKind switch
                    {
                        System.Text.Json.JsonValueKind.String => statusProp.GetString() ?? string.Empty,
                        System.Text.Json.JsonValueKind.Number => statusProp.GetInt32() switch
                        {
                            1 => "Stopped", 2 => "StartPending", 3 => "StopPending", 4 => "Running",
                            5 => "ContinuePending", 6 => "PausePending", 7 => "Paused", _ => "Unknown"
                        },
                        _ => string.Empty
                    };
                }
                rows.Add((nameProp.GetString() ?? string.Empty, status));
            }
        }
        catch (Exception ex)
        {
            ctx?.Log(DiagnosticSeverity.Warning, $"Failed to parse service status JSON: {ex.GetType().Name} - {ex.Message}");
        }
        return rows;
    }

    public static bool ServicesRunning(IReadOnlyList<string> names, IReadOnlyList<(string Name, string Status)> statuses) =>
        names.All(n => statuses.Any(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase) && s.Status.Equals("Running", StringComparison.OrdinalIgnoreCase)));

    private async Task<bool> TryRestoreStoreAsync(string current, string backup, OperationContext ctx, CancellationToken ct)
    {
        try
        {
            if (!Directory.Exists(backup))
            {
                ctx.Log(DiagnosticSeverity.Info, "No staged update-store backup was present to restore.");
                return true;
            }
            var result = await _ps.RunAsync(RestoreStoreScript(current, backup), true, ct, TimeSpan.FromMinutes(5));
            if (result.Success)
            {
                ctx.Log(DiagnosticSeverity.Warning, "Previous Windows Update store was restored after failure.");
                return true;
            }
            ctx.Log(DiagnosticSeverity.Error, $"Rollback of the Windows Update store failed: {OutputOf(result)}");
            return false;
        }
        catch (OperationCanceledException)
        {
            ctx.Log(DiagnosticSeverity.Error, "Rollback of the Windows Update store was cancelled.");
            throw;
        }
        catch (Exception ex)
        {
            ctx.Log(DiagnosticSeverity.Error, $"Rollback of the Windows Update store failed: {ex.GetType().Name} - {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Age after which a leftover WinTune update-store backup is considered abandoned. Internal so the
    /// retention policy is asserted by tests rather than only being described in a comment.
    /// </summary>
    internal static readonly TimeSpan StaleStoreBackupRetention = TimeSpan.FromDays(7);

    /// <summary>
    /// True when an abandoned WinTune update-store backup is old enough to remove. Evaluated without
    /// elevation so a Windows Update repair does not ask for administrator approval when there is nothing
    /// to prune, which is the normal case.
    /// </summary>
    internal bool HasStaleStoreBackups(string windowsDirectory, DateTime? now = null)
    {
        try
        {
            if (!Directory.Exists(windowsDirectory)) return false;
            var cutoff = (now ?? DateTime.Now) - StaleStoreBackupRetention;
            foreach (var directory in Directory.EnumerateDirectories(windowsDirectory, "SoftwareDistribution.wintune-*"))
            {
                try
                {
                    if (Directory.GetLastWriteTime(directory) < cutoff) return true;
                }
                catch (Exception ex)
                {
                    // An unreadable candidate is treated as "not stale" so it is never removed on a guess.
                    _logger.Warn("A Windows Update store backup candidate could not be inspected", new { directory, error = ex.Message });
                }
            }
            return false;
        }
        catch (Exception ex)
        {
            _logger.Warn("Stale Windows Update store backups could not be checked", new { windowsDirectory, error = ex.Message });
            return false;
        }
    }

    private async Task<bool> PruneStaleStoreBackupsAsync(string windowsDirectory, OperationContext ctx)
    {
        if (!HasStaleStoreBackups(windowsDirectory))
        {
            ctx.Log(DiagnosticSeverity.Info, "No stale Windows Update store backups needed pruning, so no extra administrator approval was requested.");
            return true;
        }
        try
        {
            using var pruneCts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            ctx.Log(DiagnosticSeverity.Info, "Pruning stale Windows Update store backups (10 min max)...");
            var result = await _ps.RunAsync(PruneStaleStoreBackupsScript(windowsDirectory, StaleStoreBackupRetention.Days), true, pruneCts.Token, TimeSpan.FromMinutes(10));
            var text = result.StandardOutput.Trim();
            if (!result.Success)
            {
                ctx.Log(DiagnosticSeverity.Warning, $"Stale Windows Update store backups could not be pruned: {OutputOf(result)}");
                return false;
            }
            if (text.Contains("PRUNED=0", StringComparison.Ordinal))
            {
                ctx.Log(DiagnosticSeverity.Info, "No stale Windows Update store backups needed pruning.");
            }
            else
            {
                ctx.Log(DiagnosticSeverity.Info, $"Pruned stale Windows Update store backups older than {StaleStoreBackupRetention.Days} days ({text}).");
            }
            return true;
        }
        catch (Exception ex)
        {
            ctx.Log(DiagnosticSeverity.Warning, $"Stale Windows Update store backups could not be pruned: {ex.GetType().Name} - {ex.Message}");
            return false;
        }
    }

    // The script builders below are internal so tests can assert the safety invariants they encode
    // (retention window, collision-safe rollback naming, restart-what-we-stopped on failure) and can
    // validate them with the PowerShell parser without executing any destructive command.
    internal static string PruneStaleStoreBackupsScript(string windowsDirectory, int retentionDays) =>
        "$ErrorActionPreference='Continue';\n" +
        $"$root='{EscapePs(windowsDirectory)}';\n" +
        $"$cutoff=(Get-Date).AddDays(-{retentionDays});\n" +
        "$removed=0;\n" +
        "Get-ChildItem -LiteralPath $root -Directory -Filter 'SoftwareDistribution.wintune-*' -ErrorAction SilentlyContinue | " +
        "Where-Object { $_.LastWriteTime -lt $cutoff } | " +
        "ForEach-Object { try { Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction Stop; $removed++ } catch { [Console]::Error.WriteLine('WINTUNE-PRUNE-WARN=' + $_.Exception.Message) } };\n" +
        "'PRUNED=' + $removed;";

    private async Task<bool> TryRemoveStoreBackupAsync(string backup, OperationContext ctx)
    {
        try
        {
            using var removeCts = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            ctx.Log(DiagnosticSeverity.Info, "Removing temporary update-store backup (15 min max)...");
            var result = await _ps.RunAsync(RemoveStoreBackupScript(backup), true, removeCts.Token, TimeSpan.FromMinutes(15));
            if (result.Success)
            {
                ctx.Log(DiagnosticSeverity.Info, "Removed the temporary update-store backup created by this repair.");
                return true;
            }
            ctx.Log(DiagnosticSeverity.Warning, $"The temporary update-store backup could not be removed: {OutputOf(result)}");
            return false;
        }
        catch (Exception ex)
        {
            ctx.Log(DiagnosticSeverity.Warning, $"The temporary update-store backup could not be removed: {ex.GetType().Name} - {ex.Message}");
            return false;
        }
    }

    internal static string RemoveStoreBackupScript(string backup) =>
        $"if (Test-Path -LiteralPath '{EscapePs(backup)}') {{ Remove-Item -LiteralPath '{EscapePs(backup)}' -Recurse -Force -ErrorAction Stop }}";

    private async Task<bool> TryStartServicesAsync(IEnumerable<string> services, OperationContext ctx, CancellationToken ct)
    {
        try
        {
            var result = await _ps.RunAsync(StartServicesScript(services), true, ct, TimeSpan.FromMinutes(2));
            var ok = result.Success;
            ctx.Log(ok ? DiagnosticSeverity.Success : DiagnosticSeverity.Error,
                ok ? "Windows Update services are running."
                   : $"Could not restart the Windows Update services: {OutputOf(result)}");
            return ok;
        }
        catch (Exception ex)
        {
            ctx.Log(DiagnosticSeverity.Error, $"Could not restart the Windows Update services: {ex.GetType().Name} - {ex.Message}");
            return false;
        }
    }

    internal static string StopServicesAndStageScript(string storePath, string backupName) =>
        "$ErrorActionPreference='Stop';\n" +
        "$stopped=@();\n" +
        "try {\n" +
        "  foreach($name in 'wuauserv','bits','cryptsvc'){\n" +
        "    $svc=Get-Service -Name $name -ErrorAction SilentlyContinue;\n" +
        "    if($null -ne $svc -and $svc.Status -eq 'Running'){ Stop-Service -Name $name -Force -ErrorAction Stop; $stopped+=$name }\n" +
        "  }\n" +
        $"  if (Test-Path -LiteralPath '{EscapePs(storePath)}') {{ Rename-Item -LiteralPath '{EscapePs(storePath)}' -NewName '{EscapePs(backupName)}' -ErrorAction Stop }}\n" +
        "  'UPDATE-STORE-STAGED';\n" +
        "} catch {\n" +
        "  foreach($name in $stopped){ try { Start-Service -Name $name -ErrorAction SilentlyContinue } catch { [Console]::Error.WriteLine('WINTUNE-RECOVERY-WARN=' + $name + ':' + $_.Exception.Message) } }\n" +
        "  [Console]::Error.WriteLine($_.Exception.Message);\n" +
        "  exit 1;\n" +
        "}";

    internal static string StartServicesScript(IEnumerable<string> services)
    {
        var list = string.Join(",", services.Select(s => $"'{s}'"));
        return
            "$failed=@();\n" +
            $"foreach($name in @({list})){{\n" +
            "  try {\n" +
            "    $svc=Get-Service -Name $name -ErrorAction Stop;\n" +
            "    if($svc.Status -ne 'Running'){ Start-Service -Name $name -ErrorAction Stop }\n" +
            "  } catch { $failed+=$name; [Console]::Error.WriteLine('WINTUNE-START-WARN=' + $name + ':' + $_.Exception.Message) }\n" +
            "}\n" +
            "if($failed.Count -gt 0){ [Console]::Error.WriteLine('Could not start: ' + ($failed -join ',')); exit 1 }\n" +
            "'SERVICES-STARTED';";
    }

    internal static string RestoreStoreScript(string current, string backup)
    {
        var currentName = Path.GetFileName(current);
        var failedName = currentName + ".failed-" + DateTime.Now.ToString("yyyyMMddHHmmss");
        return
            $"if (Test-Path -LiteralPath '{EscapePs(backup)}') {{\n" +
            $"  if (Test-Path -LiteralPath '{EscapePs(current)}') {{ Rename-Item -LiteralPath '{EscapePs(current)}' -NewName '{EscapePs(failedName)}' -ErrorAction Stop }}\n" +
            $"  Rename-Item -LiteralPath '{EscapePs(backup)}' -NewName '{EscapePs(currentName)}' -ErrorAction Stop\n" +
            "}";
    }

    /// <summary>
    /// Combines a process's captured streams. SFC and some DISM output is UTF-16 when redirected, so
    /// NUL bytes can appear inside the captured text and are stripped here.
    /// </summary>
    private static string CombineOutput(ProcessResult result) =>
        (result.StandardOutput + Environment.NewLine + result.StandardError).Replace("\0", string.Empty).Trim();

    private static string FirstMeaningfulLine(string text)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length > 0) return line;
        }
        return "(no output was captured)";
    }

    /// <summary>
    /// Detects the documented DISM component-store verdicts. /CheckHealth only reports corruption that
    /// is already flagged, so a false result is a hint and not proof that the store is healthy.
    /// </summary>
    public static bool IndicatesComponentStoreCorruption(string dismOutput)
    {
        if (string.IsNullOrWhiteSpace(dismOutput)) return false;
        if (dismOutput.Contains("No component store corruption detected", StringComparison.OrdinalIgnoreCase)) return false;
        if (dismOutput.Contains("The component store is repairable", StringComparison.OrdinalIgnoreCase)) return true;
        if (dismOutput.Contains("The component store is not repairable", StringComparison.OrdinalIgnoreCase)) return true;
        if (dismOutput.Contains("component store corruption", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// Parses the documented SFC /scannow verdict from its output. SFC writes UTF-16 text, so callers
    /// must strip NUL bytes first (see <see cref="CombineOutput"/>). <see cref="SfcVerdict.Unknown"/>
    /// means the output was not recognized, which is expected on non-English Windows; callers should
    /// then fall back to the process exit code.
    /// </summary>
    public static SfcVerdict ParseSfcVerdict(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return SfcVerdict.Unknown;
        var text = output.Replace("\0", string.Empty);
        if (text.Contains("did not find any integrity violations", StringComparison.OrdinalIgnoreCase)) return SfcVerdict.NoViolations;
        if (text.Contains("successfully repaired them", StringComparison.OrdinalIgnoreCase)) return SfcVerdict.Repaired;
        if (text.Contains("was unable to fix some of them", StringComparison.OrdinalIgnoreCase)) return SfcVerdict.Unrepaired;
        if (text.Contains("could not perform the requested operation", StringComparison.OrdinalIgnoreCase)) return SfcVerdict.CouldNotRun;
        return SfcVerdict.Unknown;
    }

    private static string OutputOf(ProcessResult result)
    {
        var text = (string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError).Trim();
        return text.Length == 0 ? $"exit code {result.ExitCode}" : text;
    }

    private static string EscapePs(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}

/// <summary>The documented outcome of <c>sfc /scannow</c> as reported in its console output.</summary>
public enum SfcVerdict
{
    /// <summary>The output was not recognized (for example, localized Windows); use the exit code instead.</summary>
    Unknown,
    /// <summary>"Windows Resource Protection did not find any integrity violations."</summary>
    NoViolations,
    /// <summary>"Windows Resource Protection found corrupt files and successfully repaired them."</summary>
    Repaired,
    /// <summary>"Windows Resource Protection found corrupt files but was unable to fix some of them."</summary>
    Unrepaired,
    /// <summary>"Windows Resource Protection could not perform the requested operation."</summary>
    CouldNotRun
}
