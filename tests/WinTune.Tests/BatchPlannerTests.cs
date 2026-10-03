using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// Parallel planning and local machine selection.
/// </summary>
public sealed class BatchPlannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-batch-{Guid.NewGuid():N}");
    private readonly JsonlLogger _log;
    private readonly MachineProfileService _machines;

    public BatchPlannerTests()
    {
        Directory.CreateDirectory(_root);
        _log = new JsonlLogger(Path.Combine(_root, "l.jsonl"));
        _machines = new MachineProfileService(_root, _log);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private OperationContext NewContext() => new("batch", _log);
    private BatchPlannerService Planner => new();
    private OperationCatalog Catalog => ServiceContainer.Create(_root).Catalog;

    // --- Waves --------------------------------------------------------------

    [Fact]
    public void OperationsWithNoDeclaredConflictAllGoInOneWave()
    {
        var plan = Planner.Plan(["storage-analyze", "system-diagnose", "battery-report"]);

        Assert.Single(plan.Waves);
        Assert.Equal(3, plan.JobCount);
        Assert.Contains("all run sequentially", plan.Summary);

        // IsParallel means "more than one wave", so a genuinely conflict-free set is the case where it is false.
        Assert.False(plan.IsParallel);
    }

    [Fact]
    public void ASetThatSplitsReportsThatItCanOverlap()
    {
        var plan = Planner.Plan(["cleanup-deep", "repair-windows", "storage-analyze"]);

        Assert.True(plan.IsParallel);
        Assert.Contains("can run at once", plan.Summary);
    }

    [Fact]
    public void ConflictingOperationsAreSeparatedIntoWaves()
    {
        var plan = Planner.Plan(["cleanup-deep", "repair-windows", "storage-analyze"]);

        // cleanup-deep and repair-windows conflict, so they cannot share a wave. storage-analyze conflicts with
        // neither and is co-scheduled with whichever is placed first rather than being left to run alone.
        Assert.Equal(2, plan.Waves.Count);
        Assert.Contains("storage-analyze", plan.Waves[0]);
        Assert.Contains("cleanup-deep", plan.Waves[0]);
        Assert.Equal(["repair-windows"], plan.Waves[1]);
    }

    [Fact]
    public void TwoCompatibleOperationsAreNotSplitAcrossWavesJustBecauseAThirdIsIncompatible()
    {
        // The over-conservative version refused this arrangement, giving three waves where two suffice - exactly
        // the kind of caution that makes a parallelism feature pointless. storage-analyze and battery-report
        // conflict with nothing, so they should be co-scheduled even though cleanup-deep and repair-windows
        // cannot be.
        var plan = Planner.Plan(["cleanup-deep", "repair-windows", "storage-analyze", "battery-report"]);

        Assert.Equal(2, plan.Waves.Count);
        Assert.Contains("storage-analyze", plan.Waves[0]);
        Assert.Contains("battery-report", plan.Waves[0]);
        Assert.Equal(["repair-windows"], plan.Waves[1]);
    }

    [Fact]
    public void ConflictsAreSymmetricSoNeitherOperationIsTreatedAsTheSpecialOne()
    {
        var forward = Planner.Plan(["cleanup-deep", "recycle-bin"]);
        var reverse = Planner.Plan(["recycle-bin", "cleanup-deep"]);

        Assert.Equal(forward.Waves.Count, reverse.Waves.Count);
        Assert.Equal(2, forward.Waves.Count);
    }

    [Fact]
    public void NoTwoConflictingOperationsEverEndUpInTheSameWave()
    {
        var plan = Planner.Plan(BatchPlannerService.Rules.SelectMany(r => new[] { r.OperationId })
            .Concat(BatchPlannerService.Rules.SelectMany(r => r.ConflictsWith))
            .Distinct(StringComparer.OrdinalIgnoreCase).Append("storage-analyze"));

        foreach (var wave in plan.Waves)
        {
            for (var i = 0; i < wave.Count; i++)
            for (var j = i + 1; j < wave.Count; j++)
            {
                var conflict = BatchPlannerService.Rules.Any(r =>
                    (r.OperationId == wave[i] && r.ConflictsWith.Contains(wave[j], StringComparer.OrdinalIgnoreCase))
                    || (r.OperationId == wave[j] && r.ConflictsWith.Contains(wave[i], StringComparer.OrdinalIgnoreCase)));
                Assert.False(conflict, $"{wave[i]} and {wave[j]} conflict but share a wave");
            }
        }
    }

    [Fact]
    public void EverySelectedOperationAppearsExactlyOnceInThePlan()
    {
        // Includes every operation named by any rule, which is the case that previously produced a wave holding
        // mutually conflicting operations.
        var selected = BatchPlannerService.Rules.Select(r => r.OperationId)
            .Concat(BatchPlannerService.Rules.SelectMany(r => r.ConflictsWith))
            .Concat(["storage-analyze"])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var placed = Planner.Plan(selected).Waves.SelectMany(w => w).ToList();

        Assert.Equal(selected.Count, placed.Count);
        Assert.Equal(selected.OrderBy(x => x, StringComparer.OrdinalIgnoreCase),
            placed.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void ThePlanIsReproducibleRatherThanDependingOnHashOrdering()
    {
        var first = Planner.Plan(["storage-analyze", "cleanup-deep", "repair-windows"]);
        var second = Planner.Plan(["repair-windows", "cleanup-deep", "storage-analyze"]);

        Assert.Equal(
            first.Waves.Select(w => string.Join(",", w)),
            second.Waves.Select(w => string.Join(",", w)));
    }

    [Fact]
    public void DuplicateOperationsAreCollapsedRatherThanRunTwice()
    {
        var plan = Planner.Plan(["storage-analyze", "STORAGE-ANALYZE", "storage-analyze"]);

        Assert.Equal(1, plan.JobCount);
    }

    [Fact]
    public void NothingSelectedProducesNoWavesAndSaysSo()
    {
        var plan = Planner.Plan([]);

        Assert.Empty(plan.Waves);
        Assert.Equal("Nothing selected.", plan.Summary);
    }

    [Fact]
    public void OnlyRealResourceConflictsAreDeclared()
    {
        // Padding the rule list with everything cautious turns parallelism into a fiction.
        var real = BatchPlannerService.Rules.SelectMany(r => r.ConflictsWith).Distinct(StringComparer.OrdinalIgnoreCase);

        Assert.DoesNotContain("storage-analyze", real);
        Assert.DoesNotContain("system-diagnose", real);
        Assert.DoesNotContain("battery-report", real);
    }

    [Fact]
    public void EveryDeclaredConflictNamesAnOperationThatExists()
    {
        foreach (var rule in BatchPlannerService.Rules)
        {
            Assert.True(Catalog.TryGet(rule.OperationId, out _), $"{rule.OperationId} is not in the catalog");
            foreach (var partner in rule.ConflictsWith)
            {
                Assert.True(Catalog.TryGet(partner, out _), $"{partner} is not in the catalog");
            }
            Assert.False(string.IsNullOrWhiteSpace(rule.Reason));
        }
    }

    // --- Local selection ----------------------------------------------------

    [Fact]
    public void FilteringSelectsLabelsContainingTheText()
    {
        var selected = Planner.FilterMachines(["reception-01", "reception-02", "kiosk-1"], "reception");

        Assert.Equal(["reception-01", "reception-02"], selected);
    }

    [Fact]
    public void FilteringIsCaseInsensitiveAndToleratesSurroundingSpaces()
    {
        Assert.Equal(2, Planner.FilterMachines(["Reception-01", "RECEPTION-02"], "  reception ").Count);
    }

    [Fact]
    public void AnEmptyFilterSelectsEverything()
    {
        Assert.Equal(3, Planner.FilterMachines(["a", "b", "c"], null).Count);
        Assert.Equal(3, Planner.FilterMachines(["a", "b", "c"], "   ").Count);
    }

    [Fact]
    public async Task AFilterMatchingNothingIsReportedAsAMissRatherThanAsAnEmptyFleet()
    {
        // Silence here would read as "nothing to do" rather than "your filter matched nothing".
        _machines.RecordMachine("reception-01", "", null, NewContext());
        _machines.RecordMachine("kiosk-1", "", null, NewContext());

        var ctx = NewContext();
        await Planner.ReportFilterAsync(ctx, _machines, "nowhere");

        Assert.Contains(ctx.Events, e => e.Severity == DiagnosticSeverity.Warning
                                      && e.Message.Contains("Nothing matched", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(ctx.Events, e => e.Message.Contains("reception-01", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SelectionSaysNothingIsDiscoveredOrContacted()
    {
        var ctx = NewContext();
        await Planner.ReportFilterAsync(ctx, _machines, null);

        Assert.Contains(ctx.Events,
            e => e.Message.Contains("Nothing is discovered, probed or contacted", StringComparison.OrdinalIgnoreCase));
    }

    // --- The plan report ----------------------------------------------------

    [Fact]
    public async Task ThePlanReportSaysItIsAPlanAndNotARun()
    {
        var ctx = NewContext();
        await Planner.ReportAsync(ctx, Catalog);

        Assert.Contains(ctx.Events, e => e.Message.Contains("This is a plan, not a run", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ThePlanReportNamesWhyEachSeparatedOperationWasSeparated()
    {
        var ctx = NewContext();
        await Planner.ReportAsync(ctx, Catalog);

        Assert.Contains(ctx.Events, e => e.Message.Contains("runs on its own because it", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ThePlannerStartsNothingSoTheDecisionCanBeChallengedFirst()
    {
        // A planner that also dispatched would make "show me the plan" a destructive operation.
        var methods = typeof(BatchPlannerService).GetMethods(
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(m => m.Name).ToList();

        Assert.DoesNotContain(methods, n => n.StartsWith("Run", StringComparison.OrdinalIgnoreCase)
                                          || n.StartsWith("Execute", StringComparison.OrdinalIgnoreCase)
                                          || n.StartsWith("Dispatch", StringComparison.OrdinalIgnoreCase)
                                          || n.StartsWith("Start", StringComparison.OrdinalIgnoreCase));
    }
}