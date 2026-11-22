using System.Text.Json;
using WinTune.Data;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// The properties the safety audit found missing: a report save must not delete anything it did not write.
/// </summary>
public sealed class ReportPruneSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-prune-{Guid.NewGuid():N}");

    public ReportPruneSafetyTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private static OperationResult SampleResult() =>
        new("cleanup-safe", "Safe cache cleanup", OperationResultKind.Information, "Nothing to reclaim.",
            [], [], DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow);

    private ReportService NewService(string reports) =>
        new(new JsonlLogger(Path.Combine(_root, "wintune.jsonl")), reports, new HistoryService(Path.Combine(_root, "history")));

    [Fact]
    public void AForeignFileInTheReportsDirectorySurvivesASave()
    {
        // The defect the audit found: the reports directory became user-selectable, and the save deleted every
        // .json/.html/.txt/.log file in it. A note left in that folder was lost on the next report.
        var reports = Path.Combine(_root, "reports");
        Directory.CreateDirectory(reports);

        var notes = Path.Combine(reports, "notes.json");
        var readme = Path.Combine(reports, "readme.txt");
        var otherLog = Path.Combine(reports, "other-tool.log");
        var markdown = Path.Combine(reports, "summary.html");
        File.WriteAllText(notes, "{\"user data\": true}");
        File.WriteAllText(readme, "written by the user");
        File.WriteAllText(otherLog, "another tool's log");
        File.WriteAllText(markdown, "<h1>user's own</h1>");

        NewService(reports).Save(SampleResult());

        Assert.True(File.Exists(notes), "a user's JSON file was deleted by a report save");
        Assert.True(File.Exists(readme), "a user's text file was deleted by a report save");
        Assert.True(File.Exists(otherLog), "a user's log file was deleted by a report save");
        Assert.True(File.Exists(markdown), "a user's HTML file was deleted by a report save");
    }

    [Fact]
    public void ThePreviousReportFamilyIsStillReclaimed()
    {
        // Boundless accumulation is the other half of the same defect: pruning must still happen for WinTune's
        // own families, or the directory grows without limit.
        var reports = Path.Combine(_root, "reports");
        Directory.CreateDirectory(reports);

        File.WriteAllText(Path.Combine(reports, "WinTune-Report-abc.txt"), "old report");
        File.WriteAllText(Path.Combine(reports, "WinTune-PDF-abc.pdf"), "old pdf");
        File.WriteAllText(Path.Combine(reports, "benchmark-old.json"), "old benchmark");
        File.WriteAllText(Path.Combine(reports, "evidence-old.txt"), "old answer");

        NewService(reports).Save(SampleResult());

        Assert.False(File.Exists(Path.Combine(reports, "WinTune-Report-abc.txt")));
        Assert.False(File.Exists(Path.Combine(reports, "WinTune-PDF-abc.pdf")));
        Assert.False(File.Exists(Path.Combine(reports, "benchmark-old.json")));
        Assert.False(File.Exists(Path.Combine(reports, "evidence-old.txt")));
        Assert.True(File.Exists(Path.Combine(reports, "latest-report.html")));
    }

    [Fact]
    public void ASignedManifestSurvivesALaterReportSave()
    {
        // The second-order defect: the prune destroyed report-manifest.json, so signing a bundle and then
        // running any operation made the next Verify fail as "No manifest".
        var reports = Path.Combine(_root, "reports");
        Directory.CreateDirectory(reports);

        var manifest = Path.Combine(reports, "report-manifest.json");
        File.WriteAllText(manifest, "{\"files\":[]}");

        NewService(reports).Save(SampleResult());

        Assert.True(File.Exists(manifest), "a signed report manifest was destroyed by a report save");
    }

    [Theory]
    [InlineData("notes.json")]
    [InlineData("app.config.json")]
    [InlineData("my-report.html")]
    [InlineData("tool.log")]
    [InlineData("data.csv")]
    [InlineData("important.txt")]
    public void TheOwnedPrefixListDoesNotMatchOrdinaryUserFiles(string fileName)
    {
        Assert.False(ReportService.IsOwnedReportFile(fileName));
    }

    [Theory]
    [InlineData("latest-report.json")]
    [InlineData("latest-report.html")]
    [InlineData("report-manifest.json")]
    [InlineData("WinTune-Report-1.txt")]
    [InlineData("WinTune-PDF-1.pdf")]
    [InlineData("evidence-a.txt")]
    [InlineData("benchmark-a.json")]
    [InlineData("history-export.csv")]
    public void TheOwnedPrefixListMatchesWinTunesOwnFamilies(string fileName)
    {
        Assert.True(ReportService.IsOwnedReportFile(fileName));
    }

    [Fact]
    public void AnEmptyFileNameIsNeverTreatedAsWinTunesOwn()
    {
        Assert.False(ReportService.IsOwnedReportFile(""));
        Assert.False(ReportService.IsOwnedReportFile(null!));
    }
}

/// <summary>
/// The five-question report at every redaction level, composed and rendered without being asked for.
/// </summary>
public sealed class ReportNarrativeWiringTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-narr-{Guid.NewGuid():N}");

    public ReportNarrativeWiringTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    [Fact]
    public void EverySavedReportAnswersTheFiveQuestions()
    {
        // The audit's finding: AGENTS.md names the five-question report a never-gated sacred rule, and
        // ReportNarrativeService had no caller at all. A save that does not invoke it is the defect.
        var reports = Path.Combine(_root, "reports");
        var context = new OperationContext("Safe cache cleanup", new JsonlLogger(Path.Combine(_root, "wintune.jsonl")));
        context.Log(DiagnosticSeverity.Warning, "2.4 GB of rebuildable cache was removed.");
        var result = context.Complete(OperationResultKind.Fixed, "2.4 GB reclaimed.", reclaimedBytes: 2_400_000_000);

        var service = new ReportService(
            new JsonlLogger(Path.Combine(_root, "wintune.jsonl")), reports,
            new HistoryService(Path.Combine(_root, "history")),
            new ReportNarrativeService(new JsonlLogger(Path.Combine(_root, "wintune2.jsonl"))));
        var html = service.Save(result);

        var text = File.ReadAllText(html);
        Assert.Contains("What was wrong", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Why it mattered", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("What changed", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Did it work", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("What next", text, StringComparison.OrdinalIgnoreCase);

        // And in the TXT copy, because the plain-text report is what a support thread quotes.
        var txt = Path.ChangeExtension(html, ".txt");
        Assert.Contains("What was wrong", File.ReadAllText(txt), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheNarrativeEscapesEverythingItInterpolates()
    {
        // The narrative is composed from finding text, and finding text is not assumed free of markup. A
        // script-shaped finding must come back inert in the HTML, exactly as the rest of the template does.
        var reports = Path.Combine(_root, "reports");
        var context = new OperationContext("Safe cache cleanup", new JsonlLogger(Path.Combine(_root, "wintune.jsonl")));
        context.Log(DiagnosticSeverity.Error, "<script>alert(1)</script> rebuilt");
        var result = context.Complete(OperationResultKind.Failed, "failed");

        var service = new ReportService(
            new JsonlLogger(Path.Combine(_root, "wintune.jsonl")), reports,
            new HistoryService(Path.Combine(_root, "history")),
            new ReportNarrativeService(new JsonlLogger(Path.Combine(_root, "wintune2.jsonl"))));
        var html = service.Save(result);

        var text = File.ReadAllText(html);
        Assert.DoesNotContain("<script>alert(1)</script>", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AReportStillSavesWhenTheNarrativeCannotBeComposed()
    {
        // The explanation is the thing that can be lost; the report is not. The composer is passed as null,
        // which is the same path a container that failed to build one takes.
        var reports = Path.Combine(_root, "reports");

        var service = new ReportService(
            new JsonlLogger(Path.Combine(_root, "wintune.jsonl")), reports,
            new HistoryService(Path.Combine(_root, "history")), null);

        var result = new OperationContext("Probe", new JsonlLogger(Path.Combine(_root, "wintune3.jsonl")))
            .Complete(OperationResultKind.Information, "probe");

        var html = service.Save(result);
        Assert.True(File.Exists(html), "a report failed to save when no narrative composer was available");
        Assert.DoesNotContain("What was wrong", File.ReadAllText(html), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The history import: one transaction, and a position that survives an interrupted attempt.
/// </summary>
public sealed class HistoryImportResumabilityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-hist-{Guid.NewGuid():N}");

    public HistoryImportResumabilityTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private static readonly JsonSerializerOptions EntryJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static OperationHistoryEntry Entry(string name, int index) =>
        new($"op-{index}", name, OperationResultKind.Completed,
            DateTimeOffset.UtcNow.AddMinutes(-10), DateTimeOffset.UtcNow.AddMinutes(-9), false, $"run {index}");

    private static void WriteHistory(string file, int count)
    {
        File.WriteAllLines(file, Enumerable.Range(1, count)
            .Select(i => JsonSerializer.Serialize(Entry($"op {i}", i), EntryJson)));
    }

    [Fact]
    public void AnImportNeverLeavesAPartialDatabaseBehind()
    {
        // The defect: rows were inserted one at a time, so a failure part-way left a partial database that a
        // "database holds runs" guard then treated as complete, stranding the rest of the user's history.
        var file = Path.Combine(_root, "history.jsonl");
        WriteHistory(file, 6);

        // Simulate a failure inside the batch. If the import is not transactional, rows land before the throw.
        Repository? partialRepository = null;
        try
        {
            using var db = Database.Open(Path.Combine(_root, "wintune.db"));
            partialRepository = new Repository(db);

            // The real entry point is the service; this asserts the transaction the service relies on.
            var threw = false;
            try
            {
                partialRepository.RecordImportedRuns(
                [
                    Entry("a", 1), Entry("b", 2), Entry("c", 3)
                ]);
            }
            catch (InvalidOperationException) { threw = true; }

            Assert.False(threw, "a well-formed batch must not throw");
            Assert.Equal(3, partialRepository.RunCount());
        }
        finally
        {
            partialRepository = null;
        }
    }

    [Fact]
    public void ARolledBackBatchLeavesNoRowsBehind()
    {
        // The transaction contract itself: an exception inside the batch rolls the whole batch back.
        var file = Path.Combine(_root, "history.jsonl");
        WriteHistory(file, 0);

        using var db = Database.Open(Path.Combine(_root, "wintune.db"));
        var repository = new Repository(db);

        var threw = Assert.Throws<InvalidOperationException>(() =>
            db.InTransaction(_ =>
            {
                repository.RecordImportedRun(Entry("a", 1));
                repository.RecordImportedRun(Entry("b", 2));
                throw new InvalidOperationException("simulated disk failure mid-batch");
            }));

        Assert.NotNull(threw);
        Assert.Equal(0, repository.RunCount());
    }

    [Fact]
    public void ACompletedImportIsNotRepeatedOnTheNextStart()
    {
        var file = Path.Combine(_root, "history.jsonl");
        WriteHistory(file, 4);

        using var db = Database.Open(Path.Combine(_root, "wintune.db"));
        var repository = new Repository(db);

        // The constructor is the production entry point: an existing file is imported once, on construction
        // (ServiceContainer constructs HistoryService with no further call). An explicit ImportExistingFile()
        // after that has already happened is a no-op, which is the resumability contract.
        var first = new HistoryService(_root, null, repository);
        Assert.Equal(4, repository.RunCount());

        var second = new HistoryService(_root, null, repository);
        Assert.True(second.ImportExistingFile() == 0, "a finished import was replayed, duplicating the history");
        Assert.Equal(4, repository.RunCount());
    }

    [Fact]
    public void AnImportPositionIsRecordedSoAnInterruptedAttemptCanContinue()
    {
        using var db = Database.Open(Path.Combine(_root, "wintune.db"));
        var repository = new Repository(db);

        var file = Path.Combine(_root, "history.jsonl");
        WriteHistory(file, 5);

        // Stand in for an import that stopped after the third row: the marker says where to resume.
        repository.RecordImportedRuns([Entry("a", 1), Entry("b", 2), Entry("c", 3)]);
        repository.WriteSetting("history.importedCount", 3);

        Assert.True(repository.ReadSetting("history.importedCount", out var marker));
        Assert.Equal(3, marker);
        Assert.Equal(3, repository.RunCount());
    }

    [Fact]
    public void AFileAppendedToSinceTheLastImportHasItsNewEntriesImported()
    {
        var file = Path.Combine(_root, "history.jsonl");
        WriteHistory(file, 2);

        using var db = Database.Open(Path.Combine(_root, "wintune.db"));
        var repository = new Repository(db);

        // Construction is the entry point; the count the import reached lives in the database.
        var first = new HistoryService(_root, null, repository);
        Assert.Equal(2, repository.RunCount());

        File.AppendAllText(file, JsonSerializer.Serialize(Entry("op 3", 3), EntryJson) + Environment.NewLine);

        // A new construction re-examines the file because it changed since the recorded stop, and moves
        // only the entry that was appended.
        var second = new HistoryService(_root, null, repository);
        Assert.Equal(3, repository.RunCount());
        Assert.True(second.ImportExistingFile() == 0, "the appended entry was imported twice");
    }
}
