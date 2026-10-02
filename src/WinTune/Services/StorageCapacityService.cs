using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>A folder and the space inside it.</summary>
public sealed record FolderSize(string Path, long Bytes, int FileCount, int DirectoryCount, bool Truncated);

/// <summary>A volume and how full it is.</summary>
public sealed record VolumeInfo(
    string Label,
    string DriveLetter,
    string FileSystem,
    string HealthStatus,
    long TotalBytes,
    long FreeBytes,
    bool IsRemovable)
{
    public long UsedBytes => TotalBytes - FreeBytes;

    /// <summary>
    /// Fraction of the volume in use, from 0 to 1, or null when the size is unknown.
    /// </summary>
    public double? UsedFraction => TotalBytes > 0 ? Math.Round((double)UsedBytes / TotalBytes, 4) : null;

    public double? FreePercent => TotalBytes > 0 ? Math.Round((double)FreeBytes / TotalBytes * 100, 1) : null;

    /// <summary>Free space, formatted for display.</summary>
    public string FreeLabel => FreeBytes > 0 ? CleanupService.FormatBytes(FreeBytes) : "unknown";
}

/// <summary>The free-space level at which a finding is raised.</summary>
/// <remarks>
/// Deliberately a fixed default rather than a user setting. A threshold that depends on configuration cannot be
/// asserted in a test, and the plan asks for storage pressure alerts without asking for a preference dialog.
/// The value is a named constant so it is easy to find and easy to change deliberately.
/// </remarks>
public static class StorageThresholds
{
    /// <summary>Free space below this fraction of the volume is reported as low.</summary>
    public const double LowFreeSpaceFraction = 0.10;

    /// <summary>Free space below this fraction is reported as critical.</summary>
    public const double CriticalFreeSpaceFraction = 0.03;

    /// <summary>Free space below this absolute figure is reported as low.</summary>
    public const long LowFreeSpaceBytes = 50L * 1024 * 1024 * 1024;

    /// <summary>Free space below this absolute figure is reported even on a very large volume.</summary>
    public const long CriticalFreeSpaceBytes = 8L * 1024 * 1024 * 1024;
}

/// <summary>Volumes, folders and free-space pressure.</summary>
public sealed record StorageCapacityReport(
    IReadOnlyList<VolumeInfo> Volumes,
    IReadOnlyList<FolderSize> Folders,
    IReadOnlyList<VolumeInfo> LowOnSpace,
    IReadOnlyList<VolumeInfo> CriticalOnSpace,
    bool Truncated)
{
    public bool HasPressure => CriticalOnSpace.Count > 0 || LowOnSpace.Count > 0;

    public string Summary
    {
        get
        {
            if (Volumes.Count == 0) return "No volumes were reported.";
            var parts = new List<string> { $"{Volumes.Count} volume(s)" };
            if (CriticalOnSpace.Count > 0) parts.Add($"{CriticalOnSpace.Count} critically low on space");
            else if (LowOnSpace.Count > 0) parts.Add($"{LowOnSpace.Count} low on space");
            else parts.Add("all with adequate free space");
            if (Folders.Count > 0) parts.Add($"{Folders.Count} folder(s) measured");
            if (Truncated) parts.Add("folder measurement hit its file limit");
            return string.Join("; ", parts) + ".";
        }
    }
}

/// <summary>
/// Volume information, folder sizes and free-space pressure.
/// </summary>
/// <remarks>
/// Read-only, and the enumeration is bounded. Measuring a whole drive by walking every file is unbounded work
/// that can run for many minutes on a large disk, so each folder walk has a ceiling and reports when it hits
/// it. A size from a truncated walk is a lower bound and is labelled as one rather than presented as a total.
/// <para>
/// The pressure thresholds are documented constants rather than a setting, which keeps them assertable and keeps
/// the product from asking for a preference it does not need.
/// </para>
/// </remarks>
public sealed class StorageCapacityService
{
    internal const int MaxFolders = 40;

    /// <summary>File ceiling for one folder walk.</summary>
    internal const int MaxFilesPerFolder = 250_000;

    private readonly JsonlLogger _logger;

    public StorageCapacityService(JsonlLogger logger) => _logger = logger;

    /// <summary>Reports volumes, folder sizes and free-space pressure.</summary>
    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        foreach (var volume in report.Volumes)
        {
            ctx.Log(DiagnosticSeverity.Info,
                $"{volume.DriveLetter} ({volume.FileSystem}, {(volume.IsRemovable ? "removable" : "fixed")}): {volume.FreeLabel} free of {CleanupService.FormatBytes(volume.TotalBytes)}"
                + (volume.FreePercent is { } pct ? $" ({pct}%)" : ""));
        }

        foreach (var volume in report.CriticalOnSpace)
        {
            ctx.Find(DiagnosticSeverity.Error, $"Critically low on space: {volume.DriveLetter}",
                $"{volume.FreeLabel} free of {CleanupService.FormatBytes(volume.TotalBytes)}. Below this level, Windows Update, temp file creation and logging start to fail, and a crash can lose data that had not yet been written.",
                "Free space before running a deep cleanup. Check the largest folders below first.");
        }

        foreach (var volume in report.LowOnSpace.Where(v => !report.CriticalOnSpace.Contains(v)))
        {
            ctx.Find(DiagnosticSeverity.Warning, $"Low on space: {volume.DriveLetter}",
                $"{volume.FreeLabel} free of {CleanupService.FormatBytes(volume.TotalBytes)}, below the {StorageThresholds.LowFreeSpaceFraction:P0} advisory level.",
                "A safe or deep cleanup will usually recover a substantial amount. Nothing is removed without a preview.");
        }

        foreach (var folder in report.Folders.OrderByDescending(f => f.Bytes).Take(15))
        {
            ctx.Log(DiagnosticSeverity.Info,
                $"{folder.Path}: {CleanupService.FormatBytes(folder.Bytes)} across {folder.FileCount:N0} file(s){(folder.Truncated ? " (lower bound: measurement limit reached)" : "")}");
        }

        if (report.Truncated)
        {
            ctx.Find(DiagnosticSeverity.Info, "Folder measurement stopped at its limit",
                $"Each folder walk stops after {MaxFilesPerFolder:N0} files so that a full drive cannot hold the interface indefinitely. Sizes for the affected folders are lower bounds.",
                "Raise the limit in StorageCapacityService.MaxFilesPerFolder if a specific folder needs an exact total.");
        }

        return ctx.Complete(
            report.CriticalOnSpace.Count > 0 || report.LowOnSpace.Count > 0
                ? OperationResultKind.UserActionRequired
                : OperationResultKind.Information,
            report.Summary);
    }

    /// <summary>Reads volumes and measures folders.</summary>
    public async Task<StorageCapacityReport> ReadAsync(CancellationToken ct = default)
    {
        var volumes = ReadVolumes();
        var folders = MeasureFolders(ct);
        var low = volumes.Where(IsLow).ToList();
        var critical = volumes.Where(IsCritical).ToList();
        return new StorageCapacityReport(volumes, folders, low, critical, folders.Any(f => f.Truncated));
    }

    /// <summary>
    /// Reads fixed and removable volumes through the drive-info API.
    /// </summary>
    /// <remarks>
    /// Volume information is the one thing Windows exposes reliably through managed APIs, so this needs no
    /// PowerShell and cannot be defeated by the JSON-encoder problem. DriveInfo reports 0 for Ready state on an
    /// empty card reader slot, and those are filtered out rather than reported as a zero-byte volume.
    /// </remarks>
    internal static IReadOnlyList<VolumeInfo> ReadVolumes()
    {
        var volumes = new List<VolumeInfo>();
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return volumes; }

        foreach (var drive in drives)
        {
            try
            {
                if (!drive.IsReady) continue;
                var format = SafeFormat(drive);
                // An empty card reader slot reports no format. Skip those rather than reporting a zero-byte
                // volume that the user would then be told is critically low on space.
                if (string.IsNullOrWhiteSpace(format)) continue;
                volumes.Add(new VolumeInfo(
                    SafeLabel(drive),
                    drive.Name,
                    format,
                    SafeIsReady(drive),
                    drive.TotalSize,
                    drive.AvailableFreeSpace,
                    drive.DriveType == DriveType.Removable));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // A volume that disappears mid-enumeration is expected on removable media.
            }
        }
        return volumes.OrderBy(v => v.DriveLetter, StringComparer.Ordinal).ToList();
    }

    private static string SafeFormat(DriveInfo drive)
    {
        try { return drive.DriveFormat ?? ""; } catch { return ""; }
    }

    private static string SafeLabel(DriveInfo drive)
    {
        try { return drive.VolumeLabel ?? ""; } catch { return ""; }
    }

    /// <summary>
    /// Reports the volume's readiness state as a string.
    /// </summary>
    /// <remarks>
    /// DriveInfo exposes <c>IsReady</c> as a boolean rather than the fuller status enum the older API had. The
    /// caller's interest is whether the volume is usable, which is what this answers.
    /// </remarks>
    private static string SafeIsReady(DriveInfo drive)
    {
        try { return drive.IsReady ? "Ready" : "Not ready"; } catch { return "Unknown"; }
    }

    /// <summary>
    /// True when free space is below the advisory level.
    /// </summary>
    /// <remarks>
    /// Both the fraction and the absolute figure must be below their limits. A percentage on its own reports
    /// 800 GB free on a 16 TB volume as "low", which trains the user to ignore the finding.
    /// </remarks>
    internal static bool IsLow(VolumeInfo volume) =>
        (FreeFraction(volume) is { } f && f < StorageThresholds.LowFreeSpaceFraction)
        && volume.FreeBytes > 0
        && volume.FreeBytes < StorageThresholds.LowFreeSpaceBytes;

    /// <summary>
    /// True when free space is critically low.
    /// </summary>
    /// <remarks>
    /// Either the fraction or the absolute figure triggers it. A 16 TB volume at 5% free is 800 GB and is not in
    /// trouble; a 128 GB drive at 5% free has 6 GB and will start failing Windows Update. An absolute floor
    /// catches the second case, which a pure percentage never would.
    /// </remarks>
    internal static bool IsCritical(VolumeInfo volume) =>
        (FreeFraction(volume) is { } f && f < StorageThresholds.CriticalFreeSpaceFraction)
        || (volume.FreeBytes > 0 && volume.FreeBytes < StorageThresholds.CriticalFreeSpaceBytes);

    private static double? FreeFraction(VolumeInfo volume) =>
        volume.TotalBytes > 0 ? (double)volume.FreeBytes / volume.TotalBytes : null;

    /// <summary>Measures the well-known large folders a user is most likely to be looking for.</summary>
    internal IReadOnlyList<FolderSize> MeasureFolders(CancellationToken ct)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        var candidates = new List<string>();
        void Consider(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (Directory.Exists(path)) candidates.Add(path);
        }

        Consider(Path.Combine(userProfile, "Downloads"));
        Consider(Path.Combine(userProfile, "Desktop"));
        Consider(Path.Combine(userProfile, "Videos"));
        Consider(Path.Combine(local, "Temp"));
        Consider(Path.Combine(local, "Packages"));
        Consider(Path.Combine(local, "Microsoft", "Edge"));
        Consider(Path.Combine(local, "Google", "Chrome"));
        Consider(Path.Combine(local, "CrashDumps"));
        Consider(Path.Combine(windows, "Temp"));
        Consider(Path.Combine(windows, "SoftwareDistribution", "Download"));
        Consider(Path.Combine(windows, "Minidump"));
        Consider(Path.Combine(windows, "Memory.dmp"));

        var measured = new List<FolderSize>();
        foreach (var path in candidates.Take(MaxFolders))
        {
            ct.ThrowIfCancellationRequested();
            measured.Add(MeasureOne(path, ct));
        }
        return measured;
    }

    /// <summary>Measures one path, treating a file and a folder the same way.</summary>
    internal FolderSize MeasureOne(string path, CancellationToken ct)
    {
        try
        {
            if (File.Exists(path))
            {
                return new FolderSize(path, new FileInfo(path).Length, 1, 0, false);
            }
            if (!Directory.Exists(path)) return new FolderSize(path, 0, 0, 0, false);

            long bytes = 0;
            var files = 0;
            var directories = 0;
            var truncated = false;

            foreach (var file in FileSafety.EnumerateFilesSafe(path, ct, maxEntries: MaxFilesPerFolder))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    bytes = checked(bytes + new FileInfo(file).Length);
                    files++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.Warn("Folder measurement could not read a file", new { file });
                }
            }
            if (FileSafety.LimitReached) truncated = true;

            try { directories = Directory.GetDirectories(path, "*", SearchOption.AllDirectories).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A deep tree that refuses enumeration still has a usable file total.
            }

            return new FolderSize(path, bytes, files, directories, truncated);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new FolderSize(path, 0, 0, 0, false);
        }
    }
}