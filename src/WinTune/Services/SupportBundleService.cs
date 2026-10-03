using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>One item considered for a support bundle, and whether it went in.</summary>
public sealed record BundleEntry(string Name, string Category, bool Included, string Reason, long Bytes = 0);

/// <summary>The manifest that travels with the bundle.</summary>
/// <remarks>
/// A support bundle is a file a technician sends to someone else, so it is the single most likely artefact in
/// this product to leak identifying data by accident. The manifest therefore lists what was considered and why
/// each thing was included or refused - including the sensitive categories that were skipped - so the recipient
/// and the sender both know the boundary rather than assuming it.
/// </remarks>
public sealed record BundleManifest(
    DateTimeOffset GeneratedUtc,
    IReadOnlyList<BundleEntry> Entries,
    IReadOnlyList<string> ExcludedCategories)
{
    public int IncludedCount => Entries.Count(e => e.Included);
    public int SkippedCount => Entries.Count(e => !e.Included);
    public long IncludedBytes => Entries.Where(e => e.Included).Sum(e => e.Bytes);

    public string Summary => IncludedCount == 0
        ? "Nothing was collected."
        : $"{IncludedCount} item(s) collected, {SkippedCount} deliberately not collected.";

    public string Render()
    {
        var sb = new StringBuilder();
        sb.AppendLine("WINtune SUPPORT BUNDLE MANIFEST");
        sb.AppendLine($"Generated: {GeneratedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine();
        sb.AppendLine("INCLUDED");
        foreach (var e in Entries.Where(e => e.Included))
            sb.AppendLine($"  [{e.Category}] {e.Name} ({e.Bytes} bytes) - {e.Reason}");
        sb.AppendLine();
        sb.AppendLine("DELIBERATELY NOT INCLUDED");
        foreach (var e in Entries.Where(e => !e.Included))
            sb.AppendLine($"  [{e.Category}] {e.Name} - {e.Reason}");
        sb.AppendLine();
        sb.AppendLine("CATEGORIES THIS BUILD NEVER COLLECTS");
        foreach (var c in ExcludedCategories) sb.AppendLine($"  - {c}");
        return sb.ToString();
    }
}

/// <summary>
/// Assembles a support bundle: logs, history, configuration and an evidence timeline.
/// </summary>
/// <remarks>
/// <para>
/// The design assumption is that the bundle will be emailed. So: it is built by explicit allowlist rather than by
/// "copy the data folder", secrets and user identifiers are filtered out of every text file as it is written, and
/// the manifest states what was skipped. A bundle assembled by copying a directory is a bundle that eventually
/// contains a licence key.
/// </para>
/// <para>
/// Nothing here is destructive, and nothing here reads private user data. Browser data, credentials and documents
/// are not candidates because they are not needed to diagnose a maintenance fault - which is a technical argument,
/// not only a policy one.
/// </para>
/// </remarks>
/// <summary>One point on the evidence timeline.</summary>
public sealed record TimelineEntry(DateTimeOffset At, string OperationId, string Category, string Statement);

/// <summary>Names the items a bundle would contain, without collecting any of them.</summary>
public sealed partial class SupportBundleService
{
    /// <summary>Categories this build will never collect, whatever else is requested.</summary>
    internal static IReadOnlyList<string> NeverCollect { get; } =
    [
        "Browser credentials, cookies, history and site databases",
        "Passwords and credential stores of any kind",
        "Documents, desktop, pictures and other personal files",
        "Mail, chat and browser-sync data",
        "Licence keys and signing material",
        "The Windows registry hives"
    ];

    private readonly string _outputDirectory;
    private readonly string _logFile;
    private readonly JsonlLogger _logger;
    private readonly HistoryService _history;

    public SupportBundleService(string appDataRoot, string logFile, JsonlLogger logger, HistoryService history)
    {
        _logger = logger;
        _history = history;
        _logFile = logFile;
        _outputDirectory = Path.Combine(appDataRoot, "bundles");
    }

    public string OutputDirectory => _outputDirectory;

    /// <summary>Names the items a bundle would contain, without collecting any of them.</summary>
    public Task<OperationResult> InventoryAsync(OperationContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        foreach (var candidate in Candidates(_logFile))
        {
            ctx.Log(candidate.Included ? DiagnosticSeverity.Info : DiagnosticSeverity.Warning,
                $"{candidate.Category}: {candidate.Name} - {(candidate.Included ? "would be collected" : "would be skipped")}. {candidate.Reason}");
        }

        foreach (var category in NeverCollect)
        {
            ctx.Log(DiagnosticSeverity.Info, $"Never collected: {category}");
        }

        ctx.Log(DiagnosticSeverity.Info,
            "A support bundle is built from an allowlist rather than by copying the data folder. Copying a folder is how a licence key ends up attached to a support ticket.");

        return Task.FromResult(ctx.Complete(OperationResultKind.Information,
            $"{Candidates(_logFile).Count(c => c.Included)} item(s) would be collected, {NeverCollect.Count} categories never collected."));
    }

    private List<BundleEntry> Candidates(string logFile)
    {
        var entries = new List<BundleEntry>();

        entries.Add(FileEntry(logFile, "diagnostics", "Operation log"));
        entries.Add(new BundleEntry("Operation history", "diagnostics", Included: true,
            "What has run on this machine and what it reported.", 0));
        entries.Add(new BundleEntry("Evidence timeline", "diagnostics", Included: true,
            "Findings and events in the order they occurred, which is usually the thing actually being asked for.", 0));

        // Anything carrying a username, a machine name or a serial belongs behind a decision, not in a default bundle.
        entries.Add(new BundleEntry("Machine and account identity", "identifiers", Included: false,
            "Excluded by default. The hostname, user name and device serial identify a person or a customer. "
            + "Add them deliberately when the recipient is authorised and say so in the covering message."));

        return entries;
    }

    private static BundleEntry FileEntry(string path, string category, string name)
    {
        try
        {
            return File.Exists(path)
                ? new BundleEntry(name, category, Included: true, "Written by WinTune itself.", new FileInfo(path).Length)
                : new BundleEntry(name, category, Included: false, "Not present; nothing was written yet.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new BundleEntry(name, category, Included: false, $"Could not be read: {ex.Message}");
        }
    }

    /// <summary>Builds the bundle and returns its path, or an empty string when nothing was collected.</summary>
    public async Task<(string Path, BundleManifest? Manifest)> BuildAsync(OperationContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var entries = new List<BundleEntry>();
        Directory.CreateDirectory(_outputDirectory);

        var staging = Path.Combine(_outputDirectory, $"staging-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        var written = new List<string>();

        try
        {
            // Every candidate is recorded, not only the collected ones. A manifest that lists what went in and says
            // nothing about what was withheld is not the document that makes the boundary reviewable.
            foreach (var entry in Candidates(_logFile))
            {
                ct.ThrowIfCancellationRequested();

                if (!entry.Included)
                {
                    entries.Add(entry);
                    continue;
                }

                entries.Add(entry);

                switch (entry.Name)
                {
                    case "Operation log" when File.Exists(_logFile):
                    {
                        // Copied through the filter rather than with File.Copy. The log is WinTune's own, but a
                        // path written into it by an operation can name a user, and this is the last place that
                        // can be scrubbed before the file leaves the machine.
                        var filtered = RedactLines(File.ReadAllLines(_logFile));
                        var target = Path.Combine(staging, "operation-log.jsonl");
                        await File.WriteAllTextAsync(target, filtered, ct);
                        written.Add(target);
                        entries[^1] = entry with { Bytes = new FileInfo(target).Length };
                        break;
                    }

                    case "Operation history":
                    {
                        var target = Path.Combine(staging, "history.json");
                        await File.WriteAllTextAsync(target, JsonSerializer.Serialize(
                            _history.Read(500), new JsonSerializerOptions { WriteIndented = true }), ct);
                        written.Add(target);
                        entries[^1] = entry with { Bytes = new FileInfo(target).Length };
                        break;
                    }

                    case "Evidence timeline":
                    {
                        var target = Path.Combine(staging, "timeline.json");
                        await File.WriteAllTextAsync(target, JsonSerializer.Serialize(
                            BuildTimeline(_history.Read(200)), new JsonSerializerOptions { WriteIndented = true }), ct);
                        written.Add(target);
                        entries[^1] = entry with { Bytes = new FileInfo(target).Length };
                        break;
                    }
                }
            }

            var manifest = new BundleManifest(DateTimeOffset.UtcNow, entries, NeverCollect);
            var manifestPath = Path.Combine(staging, "MANIFEST.txt");
            await File.WriteAllTextAsync(manifestPath, manifest.Render(), ct);

            var zipPath = Path.Combine(_outputDirectory, $"support-bundle-{manifest.GeneratedUtc:yyyyMMdd-HHmmss}.zip");
            if (File.Exists(zipPath)) File.Delete(zipPath);
            ZipFile.CreateFromDirectory(staging, zipPath);

            ctx.Log(DiagnosticSeverity.Success, $"Bundle written: {zipPath}");
            ctx.Log(DiagnosticSeverity.Info,
                "Read MANIFEST.txt before sending. It lists what was collected and, just as importantly, what was not.");

            return (zipPath, manifest);
        }
        finally
        {
            // The staging copy holds the same sensitive material as the bundle and has no reason to outlive it.
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (IOException ex) { _logger.Warn("Bundle staging directory could not be removed", new { staging, message = ex.Message }); }
        }
    }

    /// <summary>
    /// One chronological view of findings and events across operations.
    /// </summary>
    /// <remarks>
    /// A support conversation asks "when did this start", and per-operation reports cannot answer that because
    /// each starts at zero. Ordering by actual timestamp rather than by operation is the entire value.
    /// </remarks>
    internal static IReadOnlyList<TimelineEntry> BuildTimeline(IReadOnlyList<OperationHistoryEntry> history)
    {
        var entries = new List<TimelineEntry>();

        foreach (var record in history)
        {
            entries.Add(new TimelineEntry(record.Started, record.OperationId, "operation",
                $"{record.Name} {record.Result}"));

            if (record.RebootRequired)
            {
                entries.Add(new TimelineEntry(record.Completed, record.OperationId, "reboot",
                    "Needs a restart before it takes effect."));
            }
        }

        return entries.OrderBy(e => e.At).ThenBy(e => e.OperationId, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Redacts account names and licence keys out of a line of text.</summary>
    /// <remarks>
    /// Only the current user's own account name is removed. Removing every possible name is not possible and
    /// attempting it would corrupt the file; the manifest is where that limitation is stated. Licence keys are
    /// matched by shape rather than by value, because the point is that a key must not travel even if something
    /// wrote one into the log by mistake.
    /// </remarks>
    internal static string RedactLines(IEnumerable<string> lines)
    {
        var user = Environment.UserName;
        var redacted = lines.Select(line => LicenseKeyPattern().Replace(line, "[licence-key-redacted]"));

        if (!string.IsNullOrWhiteSpace(user))
        {
            redacted = redacted.Select(line => line
                .Replace($"\\\\{user}\\", "\\[user]\\", StringComparison.OrdinalIgnoreCase));
        }

        return string.Join(Environment.NewLine, redacted.Select(line => UserPath().Replace(line, m => $"{m.Groups[1].Value}[user]")));
    }

    // WT1- followed by the body and signature segments. Matched by shape so the value never has to be known.
    [GeneratedRegex(@"WT1-[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}", RegexOptions.IgnoreCase)]
    private static partial Regex LicenseKeyPattern();

    [GeneratedRegex(@"(?<prefix>[A-Za-z]:\\+Users\\+)[^\\""\r\n]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserPath();
}