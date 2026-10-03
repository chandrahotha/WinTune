using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>Whether a job may run at the same time as another.</summary>
/// <remarks>
/// Parallelism here is decided by declared conflict, not by what happens to fail. Two DISM invocations, two
/// operations that both touch the Recycle Bin, or two operations that both restart a service, will interfere
/// with each other in ways that produce confusing partial results rather than clean errors - so anything that
/// declares a conflict runs sequentially, and the report says which.
/// </remarks>
public sealed record ParallelismRule(string OperationId, IReadOnlyList<string> ConflictsWith, string Reason);

/// <summary>A job that has been selected but not necessarily started.</summary>
public sealed record JobSelection(string OperationId, string MachineLabel);

/// <summary>The result of deciding how a set of jobs should be sequenced.</summary>
public sealed record BatchPlan(
    IReadOnlyList<IReadOnlyList<string>> Waves,
    IReadOnlyList<ParallelismRule> AppliedRules,
    int DeferredForConflict)
{
    public int JobCount => Waves.Sum(w => w.Count);
    public bool IsParallel => Waves.Count > 1;

    public string Summary => Waves.Count == 0
        ? "Nothing selected."
        : Waves.Count == 1
            ? $"{JobCount} job(s), all run sequentially."
            : $"{JobCount} job(s) in {Waves.Count} wave(s); up to {Waves.Max(w => w.Count)} can run at once.";

    public string Detail => AppliedRules.Count == 0
        ? "No operation declares a conflict, so everything could run at once."
        : string.Join(" ", AppliedRules.Select(r =>
            $"{r.OperationId} runs on its own because it {r.Reason}."));
}

/// <summary>
/// Decides what can safely run in parallel, and filters machines without contacting them.
/// </summary>
/// <remarks>
/// <para>
/// The planner is pure: it takes operation ids and returns waves. It starts nothing, so the decision can be
/// shown and challenged before any machine is touched. That matters because the planner is where "these two
/// cannot run together" becomes a fact rather than a hope.
/// </para>
/// <para>
/// Selection filters are matched locally, against labels the technician typed. Nothing is discovered or probed
/// here — enumerating a network to find machines to manage is the part of fleet work this build deliberately
/// does not do.
/// </para>
/// </remarks>
public sealed class BatchPlannerService
{
    /// <summary>
    /// Conflicts that are declared here rather than discovered by failing.
    /// </summary>
    /// <remarks>
    /// Only real resource conflicts belong in this list. Two operations that are merely "slow" are not in
    /// conflict and should be allowed to overlap; padding the list with everything cautious turns parallelism
    /// into a fiction.
    /// </remarks>
    internal static IReadOnlyList<ParallelismRule> Rules { get; } =
    [
        new("cleanup-deep",
            ["repair-windows", "repair-windows-update", "optimize-drives", "recycle-bin"],
            "runs DISM against the component store, which other component, drive and deletion operations also touch"),
        new("repair-windows",
            ["repair-windows-update", "optimize-drives", "cleanup-deep"],
            "verifies and repairs the component store while other operations expect it stable"),
        new("repair-windows-update",
            ["cleanup-deep", "repair-windows", "reboot-status"],
            "renames SoftwareDistribution and re-registers services"),
        new("docker-prune",
            ["cleanup-deep", "optimize-drives"],
            "removes images and volumes while other operations are measuring or deleting disk content"),
        new("recycle-bin",
            ["browser-cleanup", "developer-cleanup", "cleanup-safe"],
            "empties the Recycle Bin that the other cleanups have just moved files into")
    ];

    /// <summary>
    /// Groups operations into waves. Anything in the same wave is safe to run concurrently.
    /// </summary>
    public BatchPlan Plan(IEnumerable<string> operationIds)
    {
        ArgumentNullException.ThrowIfNull(operationIds);

        var distinct = operationIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.Count == 0) return new BatchPlan([], [], 0);

        var blocked = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var applied = new List<ParallelismRule>();

        foreach (var rule in Rules)
        {
            if (!distinct.Contains(rule.OperationId, StringComparer.OrdinalIgnoreCase)) continue;

            var partners = rule.ConflictsWith
                .Where(c => distinct.Contains(c, StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (partners.Count == 0) continue;

            applied.Add(rule with { ConflictsWith = partners });
            foreach (var other in partners)
            {
                if (!blocked.TryGetValue(rule.OperationId, out var a))
                    blocked[rule.OperationId] = a = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (!blocked.TryGetValue(other, out var b))
                    blocked[other] = b = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                a.Add(other);
                b.Add(rule.OperationId);
            }
        }

        var waves = new List<IReadOnlyList<string>>();
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remaining = distinct.ToList();

        while (remaining.Count > 0)
        {
            // Greedy: take the alphabetically first remaining operation, then add every other remaining operation
            // that conflicts with nothing already in this wave.
            //
            // An earlier version only admitted operations that conflicted with nothing *at all* still waiting,
            // which is safe but needlessly serial - it refused to co-schedule two operations that were perfectly
            // compatible simply because a third, incompatible one had not been placed yet. The result was three
            // waves where two suffice. Pairwise checking against the wave being built is both correct and gives
            // the overlap a technician actually asked for.
            var seed = remaining.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).First();
            var wave = new List<string> { seed };

            foreach (var candidate in remaining.Where(id => !string.Equals(id, seed, StringComparison.OrdinalIgnoreCase))
                         .OrderBy(id => id, StringComparer.OrdinalIgnoreCase))
            {
                if (!wave.Any(other => Conflicts(other, candidate, blocked))) wave.Add(candidate);
            }

            waves.Add(wave);
            foreach (var id in wave) placed.Add(id);
            remaining.RemoveAll(placed.Contains);
        }

        return new BatchPlan(waves, applied, applied.Sum(r => r.ConflictsWith.Count));
    }

    private static bool Conflicts(string a, string b, Dictionary<string, HashSet<string>> blocked) =>
        blocked.TryGetValue(a, out var set) && set.Contains(b);

    /// <summary>
    /// Filters machine labels locally, without contacting anything.
    /// </summary>
    /// <remarks>
    /// Filtering is substring matching against labels the technician typed, and it is case-insensitive. That is
    /// a convenience for a short list someone is looking at, not a query language, and the returned summary says
    /// which labels matched so a filter matching nothing is obvious.
    /// </remarks>
    public IReadOnlyList<string> FilterMachines(IEnumerable<string> knownLabels, string? filter)
    {
        ArgumentNullException.ThrowIfNull(knownLabels);

        var labels = knownLabels.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (string.IsNullOrWhiteSpace(filter)) return labels;

        return labels.Where(l => l.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Reports the plan for a set of operations without running anything.</summary>
    public async Task<OperationResult> ReportAsync(OperationContext ctx, OperationCatalog catalog, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(catalog);

        // Planned across the whole catalog, not just the paid operations. Every operation that declares a conflict is a
        // Community repair or cleanup - a technician running a Pro template on a Community-edition machine still
        // reaches cleanup-deep and repair-windows, so scoping the plan to paid operations would report that
        // nothing can conflict.
        var selected = catalog.Describe().Select(d => d.Id).ToList();

        var plan = Plan(selected);

        ctx.Log(DiagnosticSeverity.Info, plan.Summary);
        ctx.Log(DiagnosticSeverity.Info, plan.Detail);

        for (var i = 0; i < plan.Waves.Count; i++)
        {
            ctx.Log(DiagnosticSeverity.Info, $"  wave {i + 1}: {string.Join(", ", plan.Waves[i])}");
        }

        var readOnly = selected.Count(id => catalog.TryGet(id, out var op) && op.ReadOnly);
        ctx.Log(DiagnosticSeverity.Info,
            $"{readOnly} of {selected.Count} selected operations are read-only. Read-only operations can safely run together; "
            + "the waves above are the conservative plan that also holds for the rest.");

        ctx.Log(DiagnosticSeverity.Info,
            "This is a plan, not a run. Nothing was started, and parallel jobs are not dispatched by this operation.");

        await Task.CompletedTask;
        return ctx.Complete(OperationResultKind.Information, plan.Summary);
    }

    /// <summary>Reports what the local machine filter would select.</summary>
    public Task<OperationResult> ReportFilterAsync(OperationContext ctx, MachineProfileService machines, string? filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(machines);

        var (known, failed) = machines.ReadMachines();
        if (failed)
        {
            ctx.Log(DiagnosticSeverity.Error, "The machine list could not be read, so nothing can be selected from it.");
            return Task.FromResult(ctx.Complete(OperationResultKind.Failed, "The machine list could not be read."));
        }

        var selected = FilterMachines(known.Select(m => m.Label), filter);

        ctx.Log(DiagnosticSeverity.Info, $"{selected.Count} of {known.Count} machine(s) selected.");
        foreach (var label in selected) ctx.Log(DiagnosticSeverity.Info, $"  {label}");

        if (selected.Count == 0)
        {
            // Silence here would read as "nothing to do" rather than "your filter matched nothing".
            ctx.Log(DiagnosticSeverity.Warning,
                string.IsNullOrWhiteSpace(filter)
                    ? "No machines are on record yet."
                    : $"Nothing matched '{filter}'. Known labels: {string.Join(", ", known.Select(m => m.Label))}");
        }

        ctx.Log(DiagnosticSeverity.Info,
            "Filtering is local matching against labels that were typed in. Nothing is discovered, probed or contacted.");

        return Task.FromResult(ctx.Complete(OperationResultKind.Information,
            $"{selected.Count} of {known.Count} machine(s) selected."));
    }
}