using System.Text.Json;
using WinTune.Data;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// The application using the database, rather than the database merely existing.
/// </summary>
/// <remarks>
/// BUG-013 in BUGVILLA.md was that the data layer was built and proven by tests while the shipping product still
/// read and wrote history through JSONL. These tests are what close it: they assert on the wiring the container
/// actually performs, not on the repository in isolation.
/// </remarks>
public sealed class HistoryDatabaseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-hist-{Guid.NewGuid():N}");

    public HistoryDatabaseTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private static OperationResult Result(
        string id = "storage-analyze",
        OperationResultKind kind = OperationResultKind.Completed,
        bool reboot = false,
        bool withFindings = false,
        string summary = "done") =>
        new(id, id, kind, summary,
            withFindings
                ? [new DiagnosticFinding("f1", DiagnosticSeverity.Warning, "Something to note", "detail", "advice")]
                : [],
            [], DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow, reboot, null);

    // --- The container wires it --------------------------------------------

    [Fact]
    public void TheApplicationOpensTheDatabaseAndUsesItForHistory()
    {
        var container = ServiceContainer.Create(_root);

        Assert.NotNull(container.Database);
        Assert.NotNull(container.Repository);
        Assert.True(container.History.UsesDatabase);
        Assert.True(File.Exists(Path.Combine(_root, "wintune.db")));
    }

    [Fact]
    public void SaveMachineReturnsAFailedResultRatherThanThrowingWhenTheDatabaseIsUnavailable()
    {
        var container = ServiceContainer.Create(_root);
        container.Database.Dispose();
        var ctx = new OperationContext("db-test", container.Logger);

        var result = container.Repository.SaveMachine("pc-1", null, "notes", ctx);

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Contains("could not be saved", result.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(result.Findings, f => f.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void AnOperationRunThroughTheContainerReachesTheDatabase()
    {
        var container = ServiceContainer.Create(_root);
        var before = container.Repository.RunCount();

        container.History.Record(Result("full-check", OperationResultKind.Fixed));

        Assert.Equal(before + 1, container.Repository.RunCount());
        Assert.Contains(container.Repository.RecentRuns(10), r => r.OperationId == "full-check");
    }

    [Fact]
    public void FindingsReachTheDatabaseAsRowsRatherThanAsTextInsideASummary()
    {
        // The reason for the database: a report asks a question of findings, and text to be re-parsed on every
        // query is the wrong shape for that.
        var container = ServiceContainer.Create(_root);

        container.History.Record(Result(withFindings: true));

        var findings = container.Repository.Findings(limit: 100);
        Assert.Contains(findings, f => f.Title == "Something to note" && f.Severity == DiagnosticSeverity.Warning);
    }

    // --- Nothing is lost ---------------------------------------------------

    [Fact]
    public void HistoryIsStillWrittenToTheJsonlFileAsWell()
    {
        // Keeping the file is deliberate: an existing installation stays readable without a migration, the
        // exports keep working, and an unopenable database costs no history.
        var container = ServiceContainer.Create(_root);
        container.History.Record(Result("network-diagnose"));

        var file = Path.Combine(_root, "history.jsonl");
        Assert.True(File.Exists(file));
        Assert.Contains("network-diagnose", File.ReadAllText(file));
    }

    [Fact]
    public void AnExistingHistoryFileIsImportedOnFirstRunSoAnUpgradeLosesNothing()
    {
        // Build history the way a previous release would have: the file-only path, with no database involved.
        var legacyRoot = Path.Combine(Path.GetTempPath(), $"wintune-legacy-{Guid.NewGuid():N}");
        var legacy = new HistoryService(legacyRoot);
        legacy.Record(Result("cleanup-safe", OperationResultKind.Fixed));
        legacy.Record(Result("recycle-bin", OperationResultKind.Completed));
        legacy.Record(Result("storage-analyze", OperationResultKind.Information));
        Assert.False(legacy.UsesDatabase);

        // Now open the database, exactly as the container does on the next run.
        using var db = Database.Open(Path.Combine(legacyRoot, "wintune.db"));
        var repository = new Repository(db);
        Assert.Equal(0, repository.RunCount());

        var migrated = new HistoryService(legacyRoot, null, repository);

        Assert.True(migrated.UsesDatabase);
        Assert.Equal(3, repository.RunCount());
        Assert.Equal(3, migrated.Read(10).Count);

        try { Directory.Delete(legacyRoot, true); } catch (IOException) { }
    }

    [Fact]
    public void TheImportRunsOnceAndDoesNotDuplicateHistory()
    {
        var legacyRoot = Path.Combine(Path.GetTempPath(), $"wintune-legacy2-{Guid.NewGuid():N}");
        Directory.CreateDirectory(legacyRoot);
        var old = new HistoryService(legacyRoot);
        old.Record(Result("cleanup-safe"));
        old.Record(Result("recycle-bin"));

        using var db = Database.Open(Path.Combine(legacyRoot, "wintune.db"));
        var repository = new Repository(db);

        new HistoryService(legacyRoot, null, repository);
        var afterFirst = repository.RunCount();

        // Constructing again must not import a second time, and must not duplicate anything.
        var second = new HistoryService(legacyRoot, null, repository);
        second.Record(Result("storage-analyze"));

        Assert.Equal(2, afterFirst);
        Assert.Equal(3, repository.RunCount());
    }

    [Fact]
    public void ATruncatedLineInTheOldFileCostsOneEntryRatherThanTheWholeFile()
    {
        var legacyRoot = Path.Combine(Path.GetTempPath(), $"wintune-legacy3-{Guid.NewGuid():N}");
        Directory.CreateDirectory(legacyRoot);
        var old = new HistoryService(legacyRoot);
        old.Record(Result("cleanup-safe"));
        old.Record(Result("recycle-bin"));
        old.Record(Result("storage-analyze"));

        // Simulate an interrupted write, which is what a crash mid-append leaves behind.
        File.AppendAllText(Path.Combine(legacyRoot, "history.jsonl"), "{\"OperationId\":\"trunc");

        using var db = Database.Open(Path.Combine(legacyRoot, "wintune.db"));
        var repository = new Repository(db);
        var migrated = new HistoryService(legacyRoot, null, repository);

        Assert.Equal(3, repository.RunCount());
        Assert.Equal(3, migrated.Read(10).Count);
    }

    // --- Fallback -----------------------------------------------------------

    [Fact]
    public void HistoryIsStillReadableWhenTheDatabaseCannotBeOpened()
    {
        // A history screen that silently shows nothing because a database file went missing is
        // indistinguishable from a machine where nothing has ever run.
        var container = ServiceContainer.Create(_root);
        container.History.Record(Result("system-diagnose"));

        var fileOnly = new HistoryService(_root, container.Logger);
        Assert.Contains(fileOnly.Read(10), e => e.OperationId == "system-diagnose");
    }

    [Fact]
    public void WithoutADatabaseTheServiceBehavesAsItAlwaysDid()
    {
        // Two-argument construction is still supported, which is what keeps every existing test honest.
        var root = Path.Combine(_root, "fileonly");
        var service = new HistoryService(root);

        Assert.False(service.UsesDatabase);
        service.Record(Result("cleanup-safe"));
        Assert.Single(service.Read(10));
    }

    // --- Round trip fidelity ------------------------------------------------

    [Fact]
    public void EveryFieldOfARecordedRunSurvivesTheRoundTrip()
    {
        var container = ServiceContainer.Create(_root);
        var original = Result("repair-windows", OperationResultKind.PartialSuccess, reboot: true, summary: "half done");

        container.History.Record(original);
        var stored = container.Repository.RecentRuns(1)[0];

        Assert.Equal("repair-windows", stored.OperationId);
        Assert.Equal(OperationResultKind.PartialSuccess, stored.Kind);
        Assert.Equal(OperationState.RequiresReboot, stored.State);
        Assert.Equal("half done", stored.Summary);
        Assert.True(stored.RebootRequired);
        Assert.Equal(original.Completed, stored.Completed, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void AnImportedRunNeverClaimsASuccessStateWhilePendingARestart()
    {
        var legacyRoot = Path.Combine(Path.GetTempPath(), $"wintune-legacy4-{Guid.NewGuid():N}");
        Directory.CreateDirectory(legacyRoot);
        new HistoryService(legacyRoot).Record(Result("cleanup-deep", OperationResultKind.Completed, reboot: true));

        using var db = Database.Open(Path.Combine(legacyRoot, "wintune.db"));
        var repository = new Repository(db);
        new HistoryService(legacyRoot, null, repository);

        var imported = repository.RecentRuns(1)[0];
        Assert.Equal(OperationState.RequiresReboot, imported.State);
    }

    [Fact]
    public void ARunIsRecordedUnderItsCatalogIdSoHistoryCanBeGroupedByOperation()
    {
        // BUG-015. OperationId used to be the per-run instance id, so every row was unique and no query could
        // group history by operation - which defeats the index and makes "every run of storage-analyze" return
        // nothing.
        var container = ServiceContainer.Create(_root);
        container.History.Record(Result("full-check", OperationResultKind.Information));
        container.History.Record(Result("full-check", OperationResultKind.Information));
        container.History.Record(Result("network-diagnose", OperationResultKind.Information));

        var counts = container.Repository.OperationCounts().ToDictionary(c => c.OperationId, c => c.Count);

        Assert.Equal(2, counts["full-check"]);
        Assert.Equal(1, counts["network-diagnose"]);
        Assert.Equal(2, container.Repository.RecentRuns(50, "full-check").Count);
        Assert.Empty(container.Repository.RecentRuns(50, "no-such-operation"));
    }

    [Fact]
    public async Task AnOperationRunThroughTheEngineCarriesTheCatalogIdAndNotTheRunId()
    {
        var container = ServiceContainer.Create(_root);
        var operation = container.Catalog.All.First(o => o.ReadOnly);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        var result = await container.Engine.ExecuteAsync(operation, null, timeout.Token);

        Assert.Equal(operation.Id, result.OperationId);
        Assert.DoesNotContain("OP-", result.OperationId, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WorkThatIsNotACatalogOperationFallsBackToItsRunId()
    {
        // A policy change has no catalog id to record, so the instance id is the correct answer rather than a
        // placeholder pretending to be one.
        var log = new JsonlLogger(Path.Combine(_root, "l.jsonl"));
        var ctx = new OperationContext("Maintenance policy", log);

        var result = ctx.Complete(OperationResultKind.Completed, "saved");

        Assert.Equal(ctx.Id, result.OperationId);
        Assert.StartsWith("OP-", result.OperationId, StringComparison.Ordinal);
    }

    [Fact]
    public void AFailedKindIsNeverStoredAsSuccess()
    {
        var container = ServiceContainer.Create(_root);
        container.History.Record(Result("repair-audio", OperationResultKind.Failed));

        Assert.Equal(OperationState.Failed, container.Repository.RecentRuns(1)[0].State);
    }
}

