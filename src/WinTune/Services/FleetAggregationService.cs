using System.Text.Json;
using System.Text.RegularExpressions;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>One machine's exported result, as carried between machines.</summary>
public sealed record MachineSnapshot(
    string MachineLabel,
    string? Client,
    DateTimeOffset CapturedUtc,
    IReadOnlyList<string> OperationIds,
    IReadOnlyList<string> FindingTitles,
    int FindingCount,
    long ReclaimedBytes,
    double? HealthFraction)
{
    /// <summary>True when this snapshot carries enough to compare against another.</summary>
    public bool IsComparable => OperationIds.Count > 0;
}

/// <summary>How a comparison treated one machine.</summary>
public sealed record MachineComparison(
    string MachineLabel,
    bool IdenticalToBaseline,
    IReadOnlyList<string> OnlyHere,
    IReadOnlyList<string> MissingHere)
{
    public string Summary => IdenticalToBaseline
        ? $"{MachineLabel}: same operation set as the baseline."
        : $"{MachineLabel}: {OnlyHere.Count} operation(s) not in the baseline, {MissingHere.Count} baseline operation(s) missing.";
}

/// <summary>
/// Aggregates exported results from several machines and compares them, entirely offline.
/// </summary>
/// <remarks>
/// <para>
/// There is no server and no sync. A technician runs each machine separately, exports a snapshot, carries the
/// files back - on a USB stick, on a share, or by any means they already use - and aggregates them wherever they
/// happen to be. That is the same promise the rest of the product makes, and fleet work is where it would be
/// easiest to quietly break for convenience.
/// </para>
/// <para>
/// Import is strict and total. A file that is not a snapshot, or whose schema is unknown, is refused and
/// reported rather than partially absorbed, because a fleet summary that silently drops one machine out of five
/// is a summary someone will act on wrongly.
/// </para>
/// </remarks>
public sealed partial class FleetAggregationService
{
    private readonly JsonlLogger _logger;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public FleetAggregationService(JsonlLogger logger) => _logger = logger;

    // --- Export -------------------------------------------------------------

    /// <summary>Builds a snapshot from results already collected on this machine.</summary>
    public static MachineSnapshot Capture(string machineLabel, string? client, IReadOnlyList<OperationResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        var operationIds = results.Select(r => r.OperationId).Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
        var titles = results.SelectMany(r => r.Findings).Select(f => f.Title)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();

        return new MachineSnapshot(
            machineLabel,
            client,
            DateTimeOffset.UtcNow,
            operationIds,
            titles,
            results.Sum(r => r.Findings.Count),
            results.Where(r => r.ReclaimedBytes is not null).Sum(r => r.ReclaimedBytes!.Value),
            null);
    }

    public string Serialize(MachineSnapshot snapshot) => JsonSerializer.Serialize(snapshot, Json);

    // --- Import -------------------------------------------------------------

    /// <summary>
    /// Reads snapshots from a directory, refusing anything it cannot fully account for.
    /// </summary>
    public (IReadOnlyList<MachineSnapshot> Snapshots, IReadOnlyList<string> Rejected) Import(string directory)
    {
        var snapshots = new List<MachineSnapshot>();
        var rejected = new List<string>();

        if (!Directory.Exists(directory))
        {
            return (snapshots, [$"No such directory: {directory}"]);
        }

        foreach (var file in Directory.GetFiles(directory, "*.json", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(file);
            try
            {
                var snapshot = JsonSerializer.Deserialize<MachineSnapshot>(File.ReadAllText(file), Json);
                if (snapshot is null || string.IsNullOrWhiteSpace(snapshot.MachineLabel))
                {
                    rejected.Add($"{name}: not a machine snapshot.");
                    continue;
                }
                if (!snapshot.IsComparable)
                {
                    rejected.Add($"{name}: contains no operations, so there is nothing to aggregate.");
                    continue;
                }
                snapshots.Add(snapshot);
            }
            catch (JsonException ex)
            {
                rejected.Add($"{name}: unreadable ({ex.Message}).");
            }
            catch (IOException ex)
            {
                rejected.Add($"{name}: could not be read ({ex.Message}).");
            }
        }

        return (snapshots, rejected);
    }

    /// <summary>
    /// Redacts a serialized snapshot for something a customer receives.
    /// </summary>
    /// <remarks>
    /// The machine label and client name are the two things a customer has already told us and the two things
    /// that must not travel to a third party. Findings that merely repeat a machine's own diagnostics are left
    /// alone; a finding whose *title* embeds a path or user name is masked, because titles are what get pasted
    /// into a ticket. This is a redaction for sharing, not a claim of full anonymisation, and the summary says so.
    /// </remarks>
    public static string Redact(string json, string machineLabel, string? client)
    {
        ArgumentNullException.ThrowIfNull(json);

        if (string.IsNullOrWhiteSpace(machineLabel) && string.IsNullOrWhiteSpace(client)) return json;

        // Longest first, so replacing "Acme Ltd - reception" does not leave " - reception" behind.
        var replacements = new[] { client, machineLabel }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!.Trim())
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(s => s.Length)
            .ToArray();

        var redacted = json;
        foreach (var value in replacements) redacted = redacted.Replace(value, "[redacted]", StringComparison.OrdinalIgnoreCase);

        // Anything that still looks like a local user path is masked regardless of label.
        redacted = LocalUserPath().Replace(redacted, m => $"{m.Groups[1].Value}[user]\\");
        return redacted;
    }

    // Matches the serialized form, where a backslash is escaped as two. Matching a single backslash found nothing
    // in a real JSON payload - every path in the file is doubled - so this silently redacted nothing.
    [GeneratedRegex(@"(?<prefix>[A-Za-z]:\\+Users\\+)[^\\""\r\n]+", RegexOptions.IgnoreCase)]
    private static partial Regex LocalUserPath();

    // --- Aggregation --------------------------------------------------------

    /// <summary>Summarises a set of snapshots.</summary>
    public async Task<OperationResult> AggregateAsync(OperationContext ctx, string directory, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var (snapshots, rejected) = Import(directory);

        foreach (var reason in rejected)
        {
            // Rejections are findings, not a footnote. A fleet summary that silently omits a machine is worse
            // than one that is visibly incomplete.
            ctx.Find(DiagnosticSeverity.Warning, "Snapshot rejected: " + reason,
                "This file was not aggregated. Nothing else was affected.",
                "Re-export the snapshot from that machine, or remove the file from the directory.");
        }

        if (snapshots.Count == 0)
        {
            var why = rejected.Count > 0 ? $"All {rejected.Count} file(s) were rejected." : "No snapshots were found.";
            return ctx.Complete(OperationResultKind.Information, $"{why} Nothing to aggregate.");
        }

        var labels = snapshots.Select(s => s.MachineLabel).ToList();
        var duplicates = labels.GroupBy(l => l, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        if (duplicates.Count > 0)
        {
            // Two files claiming to be the same machine would make every count below ambiguous.
            ctx.Find(DiagnosticSeverity.Error, "Duplicate machine label: " + string.Join(", ", duplicates),
                "More than one snapshot carries the same label, so per-machine figures cannot be attributed.",
                "Re-export one of them under a distinct label.");
            return ctx.Complete(OperationResultKind.UserActionRequired,
                $"{snapshots.Count} snapshot(s) loaded but {duplicates.Count} duplicate label(s) make the totals unreliable.");
        }

        var allOperations = snapshots.SelectMany(s => s.OperationIds).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var allFindings = snapshots.SelectMany(s => s.FindingTitles).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        ctx.Log(DiagnosticSeverity.Info, $"{snapshots.Count} machine(s) aggregated, captured between "
            + $"{snapshots.Min(s => s.CapturedUtc).ToLocalTime():yyyy-MM-dd} and "
            + $"{snapshots.Max(s => s.CapturedUtc).ToLocalTime():yyyy-MM-dd}.");

        foreach (var snapshot in snapshots.OrderBy(s => s.MachineLabel, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            ctx.Log(DiagnosticSeverity.Info,
                $"{snapshot.MachineLabel}: {snapshot.OperationIds.Count} operation(s), {snapshot.FindingCount} finding(s)"
                + (snapshot.ReclaimedBytes > 0 ? $", {snapshot.ReclaimedBytes / 1024.0 / 1024.0:F1} MB reclaimed" : ""));
        }

        ctx.Log(DiagnosticSeverity.Info, $"{allOperations.Count} distinct operation(s) and {allFindings.Count} distinct finding title(s) across the fleet.");

        var summary = rejected.Count == 0
            ? $"{snapshots.Count} machine(s) aggregated, {allOperations.Count} distinct operation(s), {allFindings.Count} distinct finding title(s)."
            : $"{snapshots.Count} of {snapshots.Count + rejected.Count} file(s) aggregated; {rejected.Count} rejected.";

        return ctx.Complete(OperationResultKind.Information, summary);
    }

    /// <summary>
    /// Groups machines by identical operation set, read-only.
    /// </summary>
    /// <remarks>
    /// No baseline argument, because a catalog operation has nowhere to receive one and inventing a "first
    /// machine alphabetically is the baseline" rule would produce a comparison against an arbitrary reference.
    /// Grouping answers the question a technician actually asks - which of these machines are configured the same
    /// as each other - without needing one to be nominated.
    /// </remarks>
    public Task<OperationResult> GroupAsync(OperationContext ctx, string directory, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var (snapshots, rejected) = Import(directory);
        foreach (var reason in rejected) ctx.Log(DiagnosticSeverity.Warning, "Snapshot rejected: " + reason);

        if (snapshots.Count == 0)
        {
            return Task.FromResult(ctx.Complete(OperationResultKind.Information, "No snapshots were loaded, so there is nothing to group."));
        }

        var duplicates = snapshots.GroupBy(s => s.MachineLabel, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicates.Count > 0)
        {
            return Task.FromResult(ctx.Complete(OperationResultKind.UserActionRequired,
                $"{duplicates.Count} duplicate label(s) ({string.Join(", ", duplicates)}) make grouping unreliable."));
        }

        var groups = snapshots
            .GroupBy(s => string.Join("|", s.OperationIds.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ToList();

        var index = 0;
        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            index++;
            var labels = group.Select(s => s.MachineLabel).OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();
            var operations = group.First().OperationIds.Count;

            ctx.Log(group.Count() > 1 ? DiagnosticSeverity.Info : DiagnosticSeverity.Success,
                $"Group {index}: {labels.Count} machine(s), {operations} operation(s) - {string.Join(", ", labels.Take(6))}"
                + (labels.Count > 6 ? $" (+{labels.Count - 6} more)" : ""));

            // A group of one is a configuration no other machine shares. That is worth surfacing explicitly,
            // because it is usually the machine someone is asking about.
            if (group.Count() == 1)
            {
                ctx.Log(DiagnosticSeverity.Info, $"  {labels[0]} matches no other machine in this set.");
            }
        }

        var matched = groups.Where(g => g.Count() > 1).Sum(g => g.Count());
        ctx.Log(DiagnosticSeverity.Info,
            "Sharing an operation set means sharing a configuration, not sharing a condition. This is not a health comparison.");

        return Task.FromResult(ctx.Complete(OperationResultKind.Information,
            $"{snapshots.Count} machine(s) in {groups.Count} distinct configuration(s); {matched} machine(s) matched another."));
    }

    /// <summary>Compares machines against a baseline machine, read-only.</summary>
    public Task<OperationResult> CompareAsync(OperationContext ctx, string directory, string baselineLabel, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var (snapshots, rejected) = Import(directory);
        foreach (var reason in rejected) ctx.Log(DiagnosticSeverity.Warning, "Snapshot rejected: " + reason);

        var baseline = snapshots.FirstOrDefault(s => string.Equals(s.MachineLabel, baselineLabel, StringComparison.OrdinalIgnoreCase));
        if (baseline is null)
        {
            var known = snapshots.Count == 0 ? "none" : string.Join(", ", snapshots.Select(s => s.MachineLabel));
            ctx.Log(DiagnosticSeverity.Error, $"No snapshot labelled '{baselineLabel}'. Machines available: {known}.");
            return Task.FromResult(ctx.Complete(OperationResultKind.Failed, $"No snapshot labelled '{baselineLabel}'."));
        }

        var baselineSet = baseline.OperationIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var comparisons = new List<MachineComparison>();

        foreach (var snapshot in snapshots.Where(s => !ReferenceEquals(s, baseline)).OrderBy(s => s.MachineLabel, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var mine = snapshot.OperationIds.ToHashSet(StringComparer.OrdinalIgnoreCase);

            // OnlyHere is what this machine ran that the baseline did not, not the reverse. Both directions are
            // reported, and they are not the same claim.
            var comparison = new MachineComparison(
                snapshot.MachineLabel,
                mine.SetEquals(baselineSet),
                mine.Except(baselineSet).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                baselineSet.Except(mine).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList());

            comparisons.Add(comparison);
            ctx.Log(comparison.IdenticalToBaseline ? DiagnosticSeverity.Success : DiagnosticSeverity.Info, comparison.Summary);
        }

        if (comparisons.Count == 0)
        {
            return Task.FromResult(ctx.Complete(OperationResultKind.Information, "Only the baseline machine is present, so there is nothing to compare it to."));
        }

        // Not a health judgement. A machine running a different set of operations is not thereby worse, and the
        // summary must not imply one.
        ctx.Log(DiagnosticSeverity.Info,
            "A different operation set means a different machine configuration, not a worse one. Nothing here is a health verdict.");

        var identical = comparisons.Count(c => c.IdenticalToBaseline);
        return Task.FromResult(ctx.Complete(OperationResultKind.Information,
            $"{identical} of {comparisons.Count} machine(s) have the same operation set as '{baselineLabel}'."));
    }
}