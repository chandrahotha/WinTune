using System.Runtime.InteropServices;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class CleanupService
{
    private readonly JsonlLogger _logger;
    private readonly IProcessExecutor _processes;
    private readonly SafetyService _safety;
    public CleanupService(JsonlLogger logger)
    {
        // One shared ProcessRunner and one PowerShellRunner over it: the previous chained
        // constructor allocated two independent ProcessRunner instances for the same service.
        _logger = logger;
        _processes = new ProcessRunner(logger);
        _safety = new SafetyService(logger, new PowerShellRunner(_processes));
    }

    public CleanupService(JsonlLogger logger, IProcessExecutor processes, SafetyService safety) => (_logger, _processes, _safety) = (logger, processes, safety);

    public IReadOnlyList<CleanupTarget> GetSafeTargets()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var targets = new List<CleanupTarget>();
        Add(targets, new CleanupTarget("USER_TEMP", "Windows", "User temporary files", Path.GetTempPath(), OperationRisk.Safe, "Temporary files created by applications for the current user."));
        Add(targets, new CleanupTarget("CRASH_DUMPS", "Windows", "User crash dumps", Path.Combine(local, "CrashDumps"), OperationRisk.Safe, "Application crash dump files."));
        Add(targets, new CleanupTarget("DELIVERY_CACHE", "Windows", "Delivery Optimization cache", Path.Combine(local, "Microsoft", "Windows", "DeliveryOptimization", "Cache"), OperationRisk.Safe, "Local update-delivery cache."));
        Add(targets, new CleanupTarget("WINDOWS_TEMP", "Windows", "Windows temporary files", Path.Combine(windows, "Temp"), OperationRisk.Destructive, "System-wide temporary files. Locked files are skipped.", true));
        Add(targets, new CleanupTarget("WINDOWS_UPDATE_DOWNLOAD", "Windows Update", "Windows Update download cache", Path.Combine(windows, "SoftwareDistribution", "Download"), OperationRisk.Destructive, "Downloaded update payloads. Windows can rebuild this cache.", true));
        return targets;
    }

    public async Task<IReadOnlyList<CleanupEstimate>> EstimateSafeAsync(CancellationToken ct = default)
    {
        return await Task.Run(() => GetSafeTargets().Select(t => new CleanupEstimate(t.Id, t.Name, FileSafety.CalculateSize(t.Path, ct), t.Risk)).ToArray(), ct);
    }

    public async Task<OperationResult> CleanSafeAsync(OperationContext ctx, CancellationToken ct = default)
    {
        long deleted = 0;
        foreach (var target in GetSafeTargets().Where(t => t.Risk == OperationRisk.Safe))
        {
            ct.ThrowIfCancellationRequested();
            var before = FileSafety.CalculateSize(target.Path, ct);
            ctx.Step($"Cleaning {target.Name} ({FormatBytes(before)} candidates)");
            var amount = await Task.Run(() => FileSafety.DeleteFilesUnder(target.Path, IsSafeTempFile, f => _logger.Info("File deleted", new { target.Id, f }), e => ctx.Log(DiagnosticSeverity.Warning, e), ct), ct);
            deleted += amount;
            ctx.Log(DiagnosticSeverity.Success, $"{target.Name}: reclaimed {FormatBytes(amount)}");
        }
        return ctx.Complete(deleted > 0 ? OperationResultKind.Completed : OperationResultKind.Information, $"Safe cleanup completed. Reclaimed approximately {FormatBytes(deleted)}.", reclaimedBytes: deleted);
    }

    public async Task<OperationResult> DeepCleanupAsync(OperationContext ctx, CancellationToken ct = default)
    {
        // The safety layer records the restore-point outcome in this operation's own report, so the
        // user can see whether a system restore point actually existed for this change.
        await _safety.TryCreateRestorePointAsync("WinTune Deep Cleanup", ct, ctx);
        long reclaimed = 0;
        var elevated = AdminChecker.IsAdministrator();
        foreach (var id in new[] { "USER_TEMP", "WINDOWS_TEMP", "CRASH_DUMPS", "DELIVERY_CACHE", "WINDOWS_UPDATE_DOWNLOAD" })
        {
            var target = GetSafeTargets().FirstOrDefault(t => t.Id == id);
            if (target is null || !Directory.Exists(target.Path)) continue;
            // CleanupTarget.RequiresAdmin is acted on here: tell the user up front that an unelevated
            // run can only partially clean this location instead of silently reporting success.
            if (target.RequiresAdmin && !elevated)
                ctx.Find(DiagnosticSeverity.Warning, $"{target.Name} needs administrator rights",
                    $"WinTune is not running elevated, so protected files under {target.Path} will be skipped.",
                    "Close WinTune, restart it as administrator and run Deep Cleanup again to clean this location fully.");
            var amount = await Task.Run(() => FileSafety.DeleteFilesUnder(target.Path, IsSafeTempFile, onError: e => ctx.Log(DiagnosticSeverity.Warning, e), ct: ct), ct);
            reclaimed += amount;
            ctx.Log(DiagnosticSeverity.Success, $"{target.Name}: reclaimed {FormatBytes(amount)}");
        }

        ctx.Step("Run Windows component-store cleanup");
        var result = await _processes.RunAsync("DISM.exe", "/Online /Cleanup-Image /StartComponentCleanup /NoRestart", true, ct, TimeSpan.FromMinutes(30));
        ctx.Log(result.Success ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning, $"DISM component cleanup exit code: {result.ExitCode}");
        if (!result.Success) ctx.Find(DiagnosticSeverity.Warning, "Component-store cleanup did not complete", result.StandardOutput.Trim(), "Review DISM logs before repeating.");
        return ctx.Complete(result.Success ? OperationResultKind.Completed : OperationResultKind.UserActionRequired, $"Deep cleanup completed. Directly reclaimed approximately {FormatBytes(reclaimed)}.", reclaimedBytes: reclaimed);
    }

    public async Task<OperationResult> EmptyRecycleBinAsync(OperationContext ctx, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToArray();
            var driveList = drives.Length > 0 ? string.Join(", ", drives.Select(d => d.Name.TrimEnd('\\'))) : "all drives";
            ctx.Log(DiagnosticSeverity.Info, $"Emptying Recycle Bin across {drives.Length} ready fixed drive(s) ({driveList}). Note: This action is permanent and cannot be restored or rolled back.");

            var hr = SHEmptyRecycleBin(IntPtr.Zero, null, 0x00000001 | 0x00000002 | 0x00000004);
            if (hr == 0) return ctx.Complete(OperationResultKind.Completed, $"Recycle Bin emptied across {drives.Length} drive(s).");
            ctx.Find(DiagnosticSeverity.Warning, "Recycle Bin could not be emptied", $"Shell returned HRESULT 0x{hr:X8}.", "Empty the Recycle Bin from Windows Explorer and retry if necessary.");
            return ctx.Complete(OperationResultKind.UserActionRequired, "Recycle Bin cleanup did not complete.");
        }
        catch (Exception ex)
        {
            ctx.Find(DiagnosticSeverity.Warning, "Recycle Bin cleanup failed", ex.Message);
            return ctx.Complete(OperationResultKind.UserActionRequired, "Recycle Bin cleanup failed.");
        }
    }



    private static void Add(List<CleanupTarget> list, CleanupTarget t) { if (Directory.Exists(t.Path)) list.Add(t); }
    private static bool IsSafeTempFile(string file)
    {
        try
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            return ext is not ".sys" and not ".dll" and not ".exe" and not ".msi";
        }
        catch { return false; }
    }

    public static string FormatBytes(long bytes)
    {
        string[] suffix = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = Math.Max(0, bytes);
        var i = 0;
        while (value >= 1024 && i < suffix.Length - 1) { value /= 1024; i++; }
        return $"{value:0.0} {suffix[i]}";
    }

    [DllImport("Shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);
}
