using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// Offline fleet aggregation, comparison and redaction.
/// </summary>
public sealed class FleetAggregationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-fleet-{Guid.NewGuid():N}");
    private readonly JsonlLogger _log;
    private readonly FleetAggregationService _service;

    public FleetAggregationTests()
    {
        Directory.CreateDirectory(_root);
        _log = new JsonlLogger(Path.Combine(_root, "l.jsonl"));
        _service = new FleetAggregationService(_log);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private OperationContext NewContext() => new("fleet", _log);

    private static MachineSnapshot Snap(string label, params string[] operations) =>
        new(label, "Acme", DateTimeOffset.UtcNow, operations, ["a finding"], 1, 0, null);

    private void Write(string fileName, MachineSnapshot snapshot) =>
        File.WriteAllText(Path.Combine(_root, fileName), _service.Serialize(snapshot));

    private void WriteRaw(string fileName, string json) =>
        File.WriteAllText(Path.Combine(_root, fileName), json);

    // --- Import -------------------------------------------------------------

    [Fact]
    public void SnapshotsAreImportedFromAFile()
    {
        Write("a.json", Snap("pc-01", "storage-analyze"));

        var (snapshots, rejected) = _service.Import(_root);

        Assert.Empty(rejected);
        Assert.Equal("pc-01", Assert.Single(snapshots).MachineLabel);
    }

    [Fact]
    public void AFileThatIsNotASnapshotIsRejectedRatherThanPartiallyAbsorbed()
    {
        // A fleet summary that silently drops one machine out of five is one someone will act on wrongly.
        WriteRaw("notes.json", """{"hello":"world"}""");

        var (snapshots, rejected) = _service.Import(_root);

        Assert.Empty(snapshots);
        Assert.Single(rejected);
        Assert.Contains("notes.json", rejected[0]);
    }

    [Fact]
    public void AnUnreadableFileIsRejectedWithAReasonRatherThanThrowing()
    {
        WriteRaw("broken.json", "{ not json");

        var (snapshots, rejected) = _service.Import(_root);

        Assert.Empty(snapshots);
        Assert.Contains("unreadable", rejected[0]);
    }

    [Fact]
    public void ASnapshotWithNoOperationsIsRejectedAsHavingNothingToAggregate()
    {
        WriteRaw("empty.json", """{"machineLabel":"pc-02","operationIds":[]}""");

        var (snapshots, rejected) = _service.Import(_root);

        Assert.Empty(snapshots);
        Assert.Contains("nothing to aggregate", rejected[0]);
    }

    [Fact]
    public void AMissingDirectoryIsReportedRatherThanTreatedAsAnEmptyFleet()
    {
        var (snapshots, rejected) = _service.Import(Path.Combine(_root, "absent"));

        Assert.Empty(snapshots);
        Assert.Contains("No such directory", rejected[0]);
    }

    [Fact]
    public void OneBadFileDoesNotStopTheGoodOnesBeingLoaded()
    {
        Write("good.json", Snap("pc-01", "storage-analyze"));
        WriteRaw("broken.json", "{ nope");

        var (snapshots, rejected) = _service.Import(_root);

        Assert.Single(snapshots);
        Assert.Single(rejected);
    }

    // --- Duplicate labels ---------------------------------------------------

    [Fact]
    public async Task TwoSnapshotsClaimingToBeTheSameMachineStopTheSummaryRatherThanBeingAveraged()
    {
        Write("a.json", Snap("pc-01", "storage-analyze"));
        Write("b.json", Snap("PC-01", "system-diagnose"));

        var result = await _service.AggregateAsync(NewContext(), _root);

        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        Assert.Contains("duplicate label", result.Summary);
    }

    // --- Aggregation --------------------------------------------------------

    [Fact]
    public async Task AnEmptyDirectoryIsReportedAsNothingToAggregateRatherThanAsASummaryOfZeroMachines()
    {
        var result = await _service.AggregateAsync(NewContext(), _root);

        Assert.Contains("Nothing to aggregate", result.Summary);
    }

    [Fact]
    public async Task AggregationReportsTheSnapshotDateRangeSoStaleDataIsVisible()
    {
        Write("old.json", Snap("pc-01", "storage-analyze") with { CapturedUtc = DateTimeOffset.UtcNow.AddDays(-30) });
        Write("new.json", Snap("pc-02", "storage-analyze") with { CapturedUtc = DateTimeOffset.UtcNow });

        var ctx = NewContext();
        await _service.AggregateAsync(ctx, _root);

        Assert.Contains(ctx.Events, e => e.Message.Contains("captured between", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ARejectedFileIsReportedAsAFindingRatherThanAsAFootnote()
    {
        Write("good.json", Snap("pc-01", "storage-analyze"));
        WriteRaw("broken.json", "{ nope");

        var ctx = NewContext();
        var result = await _service.AggregateAsync(ctx, _root);

        Assert.Contains(ctx.Findings, f => f.Title.Contains("rejected", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("1 rejected", result.Summary);
    }

    // --- Grouping -----------------------------------------------------------

    [Fact]
    public async Task MachinesWithTheSameOperationSetAreGroupedTogether()
    {
        Write("a.json", Snap("pc-01", "storage-analyze", "system-diagnose"));
        Write("b.json", Snap("pc-02", "system-diagnose", "storage-analyze"));
        Write("c.json", Snap("pc-03", "storage-analyze"));

        var result = await _service.GroupAsync(NewContext(), _root);

        Assert.Contains("2 machine(s) matched another", result.Summary);
        Assert.Contains("2 distinct configuration(s)", result.Summary);
    }

    [Fact]
    public async Task AMachineThatMatchesNothingIsSaysSo()
    {
        // Usually the machine someone is actually asking about.
        Write("a.json", Snap("pc-01", "storage-analyze"));
        Write("b.json", Snap("pc-02", "storage-analyze"));
        Write("odd.json", Snap("pc-99", "battery-report"));

        var ctx = NewContext();
        await _service.GroupAsync(ctx, _root);

        Assert.Contains(ctx.Events, e => e.Message.Contains("pc-99 matches no other machine", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GroupingIsNotPresentedAsAHealthComparison()
    {
        Write("a.json", Snap("pc-01", "storage-analyze"));

        var ctx = NewContext();
        await _service.GroupAsync(ctx, _root);

        Assert.Contains(ctx.Events, e => e.Message.Contains("not a health comparison", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DuplicateLabelsStopGroupingToo()
    {
        Write("a.json", Snap("pc-01", "storage-analyze"));
        Write("b.json", Snap("pc-01", "system-diagnose"));

        var result = await _service.GroupAsync(NewContext(), _root);

        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
    }

    // --- Redaction ----------------------------------------------------------

    [Fact]
    public void TheClientNameAndMachineLabelAreRemovedFromAnExportedSnapshot()
    {
        var json = """{"machineLabel":"reception-pc","client":"Acme Ltd","note":"reception-pc is Acme Ltd's front desk"}""";

        var redacted = FleetAggregationService.Redact(json, "reception-pc", "Acme Ltd");

        Assert.DoesNotContain("reception-pc", redacted);
        Assert.DoesNotContain("Acme Ltd", redacted);
        Assert.Contains("[redacted]", redacted);
    }

    [Fact]
    public void AUserNameInAPathIsMaskedEvenWithoutAKnownLabel()
    {
        var json = """{"title":"failure in C:\\Users\\jsmith\\AppData\\Local\\Temp"}""";

        var redacted = FleetAggregationService.Redact(json, "pc-01", null);

        Assert.DoesNotContain("jsmith", redacted);
        Assert.Contains("[user]", redacted);
    }

    [Fact]
    public void TheLongerOfTwoOverlappingLabelsIsReplacedFirst()
    {
        // Replacing the shorter one first would leave the tail of the longer one behind.
        var json = """{"a":"Acme Ltd - reception","b":"Acme Ltd"}""";

        var redacted = FleetAggregationService.Redact(json, "reception", "Acme Ltd - reception");

        Assert.DoesNotContain("reception", redacted, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RedactionWithNothingToRedactReturnsTheInputUnchanged()
    {
        var json = """{"machineLabel":"pc-01"}""";

        // Only a blank or absent label redacts nothing. A label that genuinely appears in the payload is redacted -
        // otherwise "nothing to redact" would depend on the payload rather than on the caller's intent.
        Assert.Equal(json, FleetAggregationService.Redact(json, "  ", null));
        Assert.Equal(json, FleetAggregationService.Redact(json, "", ""));
    }

    // --- Capture ------------------------------------------------------------

    [Fact]
    public void CaptureDeduplicatesOperationsAndCountsFindings()
    {
        var results = new[]
        {
            Result("storage-analyze", 2),
            Result("storage-analyze", 1),
            Result("system-diagnose", 0)
        };

        var snapshot = FleetAggregationService.Capture("pc-01", "Acme", results);

        Assert.Equal(["storage-analyze", "system-diagnose"], snapshot.OperationIds);
        Assert.Equal(3, snapshot.FindingCount);
    }

    [Fact]
    public void CaptureSumsReclaimedBytesWithoutTreatingAbsentAsZero()
    {
        // A missing figure is not a measurement of nothing, so nulls are excluded rather than summed as 0.
        var withBytes = new[]
        {
            Result("cleanup-safe", 0, reclaimed: 1024L),
            Result("storage-analyze", 0, reclaimed: null)
        };

        Assert.Equal(1024L, FleetAggregationService.Capture("pc-01", null, withBytes).ReclaimedBytes);
    }

    [Fact]
    public async Task ASnapshotRoundTripsThroughExportAndImport()
    {
        Write("round.json", Snap("pc-01", "storage-analyze"));

        var (snapshots, _) = _service.Import(_root);

        Assert.Single(snapshots);
        Assert.Contains("storage-analyze", snapshots[0].OperationIds);
        await Task.CompletedTask;
    }

    private static OperationResult Result(string id, int findings, long? reclaimed = null) =>
        new(id, id, OperationResultKind.Information, "s",
            Enumerable.Range(0, findings).Select(i => new DiagnosticFinding($"f{i}", DiagnosticSeverity.Info, $"t{i}", "d", "a")).ToList(),
            [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, false, reclaimed);
}