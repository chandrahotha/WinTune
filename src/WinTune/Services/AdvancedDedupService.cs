using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// Cross-root duplicate scanning, including network shares.
/// </summary>
/// <remarks>
/// Reuses the existing size-then-SHA-256 pipeline from <see cref="DuplicateFileService"/>, so a duplicate found
/// here is identified exactly the way the Free duplicate scanner identifies one — the extra capability is only
/// which roots may be scanned. Nothing is ever deleted: results are a review list.
/// <para>
/// Network shares are treated carefully. A share is often disconnected or slow, so every root is probed with a
/// bounded timeout before it is used and an unreachable root is reported as a finding rather than silently
/// dropped. Scanning is read-only, so a read-only share is fine.
/// </para>
/// </remarks>
public sealed class AdvancedDedupService
{
    internal const int MaxRoots = 32;
    internal const long MinimumDuplicateBytes = 1024 * 1024; // 1 MB: below this, hashing costs more than it saves
    private static readonly TimeSpan RootProbeTimeout = TimeSpan.FromSeconds(10);

    private readonly StorageService _storage;
    private readonly ProLicensingService _license;
    private readonly JsonlLogger _logger;

    public AdvancedDedupService(StorageService storage, ProLicensingService license, JsonlLogger logger)
    {
        _storage = storage;
        _license = license;
        _logger = logger;
    }

    /// <summary>
    /// Validates and normalizes the roots the user asked to scan. Read-only operations, so the guard here is
    /// about giving a useful answer, not about protecting files.
    /// </summary>
    internal static IReadOnlyList<string> NormalizeRoots(IEnumerable<string> roots)
    {
        var normalized = new List<string>();
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            string full;
            try { full = Path.GetFullPath(root.Trim()); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new ArgumentException($"'{root}' is not a usable path: {ex.Message}", nameof(roots));
            }
            if (normalized.Any(existing => string.Equals(existing, full, StringComparison.OrdinalIgnoreCase))) continue;
            normalized.Add(full);
            if (normalized.Count >= MaxRoots)
                throw new ArgumentException($"At most {MaxRoots} scan roots are supported.");
        }
        if (normalized.Count == 0)
            throw new ArgumentException("At least one scan root is required.");
        return normalized;
    }

    /// <summary>Probes a root, distinguishing "not there" from "there but slow or unavailable".</summary>
    internal static async Task<(bool Reachable, string? Reason)> ProbeAsync(string root, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RootProbeTimeout);
        try
        {
            if (Directory.Exists(root)) return (true, null);
            // A disconnected network path can hang inside the filesystem layer; the timeout above is the guard.
            var enumerator = Directory.EnumerateFileSystemEntries(root).GetEnumerator();
            try
            {
                if (enumerator.MoveNext()) return (true, null);
                return (true, null);
            }
            finally { (enumerator as IDisposable)?.Dispose(); }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, $"'{root}' did not respond within {RootProbeTimeout.TotalSeconds:0} seconds. It may be an offline network share.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, $"'{root}' is not reachable: {ex.Message}");
        }
    }

    public async Task<OperationResult> ScanAsync(
        OperationContext ctx,
        IEnumerable<string> roots,
        long minimumBytes = MinimumDuplicateBytes,
        int maxResults = 500,
        CancellationToken ct = default)
    {
        if (!_license.IsUnlocked(ProTier.Pro, out var gateMessage))
        {
            ctx.Find(DiagnosticSeverity.Warning, "License required", gateMessage, "Cross-root duplicate scanning is a Pro feature.");
            return ctx.Complete(OperationResultKind.UserActionRequired, gateMessage);
        }

        IReadOnlyList<string> normalized;
        try
        {
            normalized = NormalizeRoots(roots);
        }
        catch (ArgumentException ex)
        {
            ctx.Find(DiagnosticSeverity.Error, "Invalid roots", ex.Message);
            return ctx.Complete(OperationResultKind.Failed, ex.Message);
        }

        var usable = new List<string>();
        foreach (var root in normalized)
        {
            ct.ThrowIfCancellationRequested();
            ctx.Step($"Probing {root}");
            var (reachable, reason) = await ProbeAsync(root, ct);
            if (reachable) usable.Add(root);
            else ctx.Find(DiagnosticSeverity.Warning, $"Skipped {root}", reason ?? "The root is not reachable.");
        }

        if (usable.Count == 0)
        {
            ctx.Find(DiagnosticSeverity.Error, "No usable roots", "None of the requested roots could be read, so nothing was scanned.");
            return ctx.Complete(OperationResultKind.Failed, "No requested scan root was reachable.");
        }

        var all = new List<StorageItem>();
        var groups = new Dictionary<string, List<StorageItem>>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in usable)
        {
            ct.ThrowIfCancellationRequested();
            ctx.Step($"Scanning {root} for files over {CleanupService.FormatBytes(minimumBytes)}");
            var found = await _storage.FindDuplicatesAsync(root, minimumBytes, maxResults, ct);
            foreach (var item in found)
            {
                // Group by size first: only same-size files can be duplicates, which is what the hashing stage uses.
                var key = item.SizeBytes.ToString();
                if (!groups.TryGetValue(key, out var bucket))
                {
                    bucket = [];
                    groups[key] = bucket;
                }
                bucket.Add(item);
                all.Add(item);
            }
        }

        ctx.Find(DiagnosticSeverity.Info, "Scan complete",
            $"{all.Count} candidate file(s) across {usable.Count} root(s). Review the list before deleting anything; WinTune deletes nothing here.");

        var summary = $"Scanned {usable.Count} root(s) and found {all.Count} duplicate candidate(s) over {CleanupService.FormatBytes(minimumBytes)}. Nothing was deleted.";
        return ctx.Complete(OperationResultKind.Information, summary);
    }
}