using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public class ReportServiceTests
{
    private static OperationResult SampleResult() => new(
        "OP-TEST-1",
        "Test operation",
        OperationResultKind.Fixed,
        "Everything was fixed.",
        [new DiagnosticFinding("F-001", DiagnosticSeverity.Warning, "Slow service", "Service X is slow.", "Restart it.")],
        [new DiagnosticEvent(DateTimeOffset.Now, DiagnosticSeverity.Info, "Step one")],
        DateTimeOffset.Now.AddSeconds(-2),
        DateTimeOffset.Now,
        RebootRequired: false,
        ReclaimedBytes: 1024);

    [Fact]
    public void Save_WritesJsonHtmlAndTextReports()
    {
        var dir = Path.Combine(Path.GetTempPath(), "WinTune-ReportTest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var logger = new JsonlLogger(Path.Combine(dir, "log.jsonl"));
            var history = new HistoryService(dir);
            var reports = new ReportService(logger, Path.Combine(dir, "reports"), history);

            var htmlPath = reports.Save(SampleResult());

            Assert.True(File.Exists(htmlPath));
            Assert.EndsWith(".html", htmlPath);
            Assert.True(File.Exists(Path.ChangeExtension(htmlPath, ".json")));
            Assert.True(File.Exists(Path.ChangeExtension(htmlPath, ".txt")));
            var html = File.ReadAllText(htmlPath);
            Assert.Contains("Slow service", html);
            Assert.Contains("Test operation", html);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Save_RecordsHistoryEntry()
    {
        var dir = Path.Combine(Path.GetTempPath(), "WinTune-ReportTest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var logger = new JsonlLogger(Path.Combine(dir, "log.jsonl"));
            var history = new HistoryService(dir);
            var reports = new ReportService(logger, Path.Combine(dir, "reports"), history);

            reports.Save(SampleResult());

            var entries = history.Read();
            Assert.Single(entries);
            Assert.Equal("Test operation", entries[0].Name);
            Assert.Equal(OperationResultKind.Fixed, entries[0].Result);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void History_ReadReturnsNewestFirst()
    {
        var dir = Path.Combine(Path.GetTempPath(), "WinTune-HistoryTest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var history = new HistoryService(dir);
            history.Record(new OperationResult("OP-A", "First", OperationResultKind.Information, "a", [], [], DateTimeOffset.Now, DateTimeOffset.Now, false, null));
            history.Record(new OperationResult("OP-B", "Second", OperationResultKind.Fixed, "b", [], [], DateTimeOffset.Now, DateTimeOffset.Now, false, null));

            var entries = history.Read();
            Assert.Equal(2, entries.Count);
            Assert.Equal("Second", entries[0].Name);
            Assert.Equal("First", entries[1].Name);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
