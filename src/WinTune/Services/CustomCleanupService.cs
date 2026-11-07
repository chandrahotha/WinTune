using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// Severity ordered for diffing, where a lower rank means better. The declaration order of
/// <see cref="DiagnosticSeverity"/> puts Success below Error, so comparing enum values directly would report a
/// fixed finding as a regression.
/// </summary>
internal static class SeverityRank
{
    public static int Of(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => 3,
        DiagnosticSeverity.Warning => 2,
        DiagnosticSeverity.Info => 1,
        DiagnosticSeverity.Success => 0,
        _ => 0
    };
}

/// <summary>A user-registered directory that WinTune is allowed to clean on request.</summary>
public sealed record CustomCleanupTarget(string Path, string Label, DateTimeOffset RegisteredUtc, long LastReclaimedBytes = 0)
{
    public string DisplayLabel => string.IsNullOrWhiteSpace(Label) ? Path : $"{Label} ({Path})";
}

/// <summary>
/// User-defined cleanup targets, kept strictly inside the existing safety model.
/// </summary>
/// <remarks>
/// This adds locations to clean; it does not relax what counts as safe. Every registered target still has to
/// clear the same guards the built-in allowlist enforces — it cannot sit inside a protected root (documents,
/// desktop, downloads, program files, Windows itself), it cannot be a reparse point or a symlink, it cannot be
/// a drive or filesystem root, and deletion still goes through the per-file protected-path check. A target is
/// registered once, explicitly, by the user, and stored in the local app data folder rather than the registry.
/// <para>
/// That is the whole point of the feature being careful: the risk being sold is "clean this build cache I own",
/// not "clean anything". The sacred rule is that the safety model is never gated behind a license, so these
/// guards apply identically in the Free and Pro tiers — the license only gates who may use the feature.
/// </para>
/// </remarks>
public sealed class CustomCleanupService
{
    internal const int MaxTargets = 64;
    private const long MaxRegistrationBytes = 64 * 1024 * 1024;

    private readonly string _targetsFile;
    private readonly ProLicensingService _license;
    private readonly JsonlLogger _logger;

    public CustomCleanupService(string appDataRoot, ProLicensingService license, JsonlLogger logger)
    {
        _license = license;
        _logger = logger;
        _targetsFile = Path.Combine(appDataRoot, "custom-targets.json");
    }

    public string TargetsFile => _targetsFile;

    public IReadOnlyList<CustomCleanupTarget> List()
    {
        if (!File.Exists(_targetsFile)) return [];

        var read = JsonStore.ReadList<CustomCleanupTarget>(_targetsFile, "custom-targets");

        if (read.HasValue) return read.Value!;

        // Recorded, and no longer read as "no targets": a corrupt or newer-schema file is a different state
        // from an absent one, and this list drives deletion decisions.
        _logger.Error("Custom cleanup targets could not be read", null, new
        {
            path = _targetsFile,
            status = read.Status.ToString(),
            detail = read.Detail
        });
        return [];
    }

    /// <summary>
    /// Registers a directory after running every guard. Returns the reason it was refused rather than a bare
    /// false, because "it did not work" is the least useful thing an operation can tell a user.
    /// </summary>
    public OperationResult Register(string path, string? label)
    {
        var ctx = new OperationContext("Register custom cleanup target", _logger);
        if (!_licenseFree(out var tierMessage)) return Gated(ctx, tierMessage);

        if (string.IsNullOrWhiteSpace(path))
        {
            return Refused(ctx, "A path is required.");
        }

        string full;
        try
        {
            full = Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Refused(ctx, $"'{path}' is not a usable path: {ex.Message}");
        }

        if (!Path.IsPathFullyQualified(full))
            return Refused(ctx, "The path must be absolute, for example D:\\BuildCache.");
        if (!Directory.Exists(full))
            return Refused(ctx, $"'{full}' does not exist or is not a directory.");

        // A drive or filesystem root would take the whole volume with it.
        if (full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length <= 2)
            return Refused(ctx, "A drive root cannot be registered. Register the specific subfolder you want cleaned.");

        var reason = RefuseReason(full);
        if (reason is not null)
            return Refused(ctx, reason);

        var existing = List();
        if (existing.Any(t => string.Equals(t.Path, full, StringComparison.OrdinalIgnoreCase)))
            return Refused(ctx, $"'{full}' is already registered.");
        if (existing.Count >= MaxTargets)
            return Refused(ctx, $"The limit of {MaxTargets} custom targets is already reached.");

        try
        {
            var updated = existing.Append(new CustomCleanupTarget(full, label?.Trim() ?? "", DateTimeOffset.Now)).ToList();
            Save(updated);
            ctx.Find(DiagnosticSeverity.Success, "Target registered",
                $"'{full}' can now be cleaned on request. The same safety checks still apply to every file inside it.",
                "Remove it again if you stop wanting it cleaned.");
            return ctx.Complete(OperationResultKind.Completed, $"Registered '{full}' as a custom cleanup target.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ctx.Find(DiagnosticSeverity.Error, "Target not saved", ex.Message);
            return ctx.Complete(OperationResultKind.Failed, $"The target could not be saved: {ex.Message}");
        }
    }

    public OperationResult Remove(string path)
    {
        var ctx = new OperationContext("Remove custom cleanup target", _logger);
        if (!_licenseFree(out var tierMessage)) return Gated(ctx, tierMessage);
        try
        {
            var full = Path.GetFullPath(path.Trim());
            var updated = List().Where(t => !string.Equals(t.Path, full, StringComparison.OrdinalIgnoreCase)).ToList();
            Save(updated);
            return ctx.Complete(OperationResultKind.Completed, $"Removed '{full}'.");
        }
        catch (Exception ex) when (ex is Exception)
        {
            return Refused(ctx, ex.Message);
        }
    }

    /// <summary>Reclaims space under every registered target. Review-only listing is available via <see cref="EstimateAsync"/>.</summary>
    public async Task<OperationResult> CleanAsync(OperationContext ctx, CancellationToken ct = default)
    {
        if (!_licenseFree(out var tierMessage)) return Gated(ctx, tierMessage);
        var targets = List();
        if (targets.Count == 0)
        {
            ctx.Find(DiagnosticSeverity.Info, "No custom targets", "No custom cleanup targets are registered.");
            return ctx.Complete(OperationResultKind.Information, "There are no custom cleanup targets to clean.");
        }

        long totalReclaimed = 0;
        var skipped = 0;
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();

            // Re-validate at clean time: a folder can be deleted or replaced with a link after registration.
            var reason = RefuseReason(target.Path);
            if (reason is not null)
            {
                ctx.Find(DiagnosticSeverity.Warning, $"Skipped {target.Path}", reason);
                skipped++;
                continue;
            }

            var reclaimed = await Task.Run(() => FileSafety.DeleteFilesUnder(
                target.Path,
                onError: message => ctx.Log(DiagnosticSeverity.Warning, $"Could not remove {message}")),
                ct);
            totalReclaimed += reclaimed;
            ctx.Step($"{target.Path}: {CleanupService.FormatBytes(reclaimed)} reclaimed");
        }

        var summary = skipped == 0
            ? $"Cleaned {targets.Count} custom target(s) and reclaimed {CleanupService.FormatBytes(totalReclaimed)}."
            : $"Cleaned {targets.Count - skipped} of {targets.Count} custom target(s) and reclaimed {CleanupService.FormatBytes(totalReclaimed)}. {skipped} were skipped for safety.";
        return ctx.Complete(OperationResultKind.Completed, summary, reclaimedBytes: totalReclaimed);
    }

    public async Task<OperationResult> EstimateAsync(OperationContext ctx, CancellationToken ct = default)
    {
        if (!_licenseFree(out var tierMessage)) return Gated(ctx, tierMessage);
        var targets = List();
        long total = 0;
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            if (RefuseReason(target.Path) is not null) continue;
            var size = await Task.Run(() => FileSafety.CalculateSize(target.Path, ct), ct);
            total += size;
            ctx.Step($"{target.Path}: {CleanupService.FormatBytes(size)}");
        }
        return ctx.Complete(OperationResultKind.Information, $"{targets.Count} custom target(s) hold {CleanupService.FormatBytes(total)}.", reclaimedBytes: total);
    }

    /// <summary>
    /// Every reason a path may not become a custom cleanup target, in the order that gives the user the most
    /// useful message. Returns null when the path is acceptable.
    /// </summary>
    internal static string? RefuseReason(string fullPath)
    {
        string full;
        try { full = Path.GetFullPath(fullPath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return $"'{fullPath}' is not a usable path: {ex.Message}";
        }

        // Refused before the existence check: a browser profile is never a valid custom target, whether or not
        // the folder currently exists. The dedicated BROWSER operation is the only path that touches browser
        // data, and it enumerates cache subdirectories only.
        if (FileSafety.IsBrowserProfilePath(full))
            return $"'{full}' is inside a browser profile, which contains passwords, cookies, sessions and history. WinTune never cleans a browser profile; use the BROWSER operation for cache directories instead.";

        if (!Directory.Exists(full)) return $"'{full}' no longer exists.";

        try
        {
            // A symlink or junction could redirect deletion somewhere the guard above never checked.
            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                return $"'{full}' is a link or junction. WinTune will not follow it, because the real target is unknown.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"'{full}' could not be inspected: {ex.Message}";
        }

        if (full.Length <= 3) return "A drive or filesystem root cannot be a cleanup target.";

        // A profile root is not itself a protected path, but it *contains* documents, the desktop, downloads,
        // app data and everything else that is. Cleaning it would delete those, so it is refused here rather
        // than relying on the per-file check to stop every one of them.
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile) && IsProfileRootOrAbove(full, profile))
            return $"'{full}' is your user profile folder, which contains your documents, desktop, downloads and application settings. WinTune will not clean it. Register the specific cache folder you mean instead.";

        if (string.Equals(full, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), StringComparison.OrdinalIgnoreCase)
            || string.Equals(full, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), StringComparison.OrdinalIgnoreCase)
            || string.Equals(full, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), StringComparison.OrdinalIgnoreCase))
            return $"'{full}' is Windows application data. WinTune never cleans it.";

        // The protected-root check is what keeps documents, desktop, downloads, program files and Windows
        // itself out of reach, regardless of what the user typed.
        if (FileSafety.IsProtectedPath(full))
            return $"'{full}' is inside a protected location (documents, desktop, downloads, pictures, program files or Windows). WinTune never cleans those, including as a custom target.";

        // Refuse any folder that *contains* a protected location, which covers profile subfolders that are not
        // themselves special folders on every Windows edition.
        foreach (var folder in new[]
        {
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.MyPictures,
            Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.CommonProgramFiles
        })
        {
            var protectedFolder = Environment.GetFolderPath(folder);
            if (string.IsNullOrEmpty(protectedFolder)) continue;
            if (FileSafety.IsPathWithin(protectedFolder, full))
                return $"'{full}' contains a protected location ({protectedFolder}). WinTune will not clean a folder that holds your files or programs. Register the specific cache folder instead.";
        }

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrEmpty(windows) && FileSafety.IsPathWithin(full, windows))
            return $"'{full}' is inside the Windows directory. Windows content is managed by Windows.";

        return null;
    }

    /// <summary>True when the path is the profile root or an ancestor of it, such as a drive root.</summary>
    internal static bool IsProfileRootOrAbove(string fullPath, string profileRoot)
    {
        var profile = Path.GetFullPath(profileRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidate = Path.GetFullPath(fullPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(candidate, profile, StringComparison.OrdinalIgnoreCase)
            || FileSafety.IsPathWithin(profile, candidate);
    }

    /// <summary>
    /// Writes the registered targets through the versioned, atomic store.
    /// </summary>
    /// <remarks>
    /// A bare write leaves a truncated file behind when a crash or a full disk interrupts it, and this file
    /// drives deletion decisions: an unreadable list must never be able to read as "no targets" without a
    /// trace. The atomic write also versions the document, so a future shape change can tell an old file from
    /// a new one instead of silently misreading it.
    /// </remarks>
    private void Save(List<CustomCleanupTarget> targets)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_targetsFile)!);
        JsonStore.Write(_targetsFile, targets, "custom-targets");
        JsonStore.ClearBackup(_targetsFile);
    }

    private bool _licenseFree(out string message) => _license.IsUnlocked(ProTier.Pro, out message);

    private OperationResult Gated(OperationContext ctx, string message)
    {
        ctx.Find(DiagnosticSeverity.Warning, "License required", message, "Custom cleanup targets are a Pro feature.");
        return ctx.Complete(OperationResultKind.UserActionRequired, message);
    }

    private static OperationResult Refused(OperationContext ctx, string reason)
    {
        ctx.Find(DiagnosticSeverity.Error, "Target refused", reason, "Choose a build or cache folder you own, not a folder of documents or programs.");
        return ctx.Complete(OperationResultKind.Failed, reason);
    }
}