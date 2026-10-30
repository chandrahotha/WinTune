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
    public void Save_HtmlEncodesEverythingThatReachedTheReport()
    {
        // The report is opened in a browser. Every string in it came from this machine - file names in
        // findings, process names, PowerShell output, raw query text - so a filename a piece of malware
        // crafted (or a process named "<script>") must never arrive as live markup. The renderer escapes
        // through one helper today; this test is what makes that a property of the product rather than a
        // habit of the current code.
        var hostile = new OperationResult(
            "OP-<script>alert(1)</script>",
            "Op <img src=x onerror=alert(2)>",
            OperationResultKind.UserActionRequired,
            "Summary <b>bold</b> <script>alert(3)</script>",
            [
                new DiagnosticFinding("F-1", DiagnosticSeverity.Warning,
                    "Finding <script>alert(4)</script> & \"quotes\" 'single'",
                    "Detail <iframe src=javascript:alert(5)></iframe>",
                    "Recommendation <script>alert(6)</script> & already-escaped-looking text")
            ],
            [new DiagnosticEvent(DateTimeOffset.Now, DiagnosticSeverity.Error, "Event <script>alert(7)</script> with \">attr breakout attempt")],
            DateTimeOffset.Now.AddSeconds(-1),
            DateTimeOffset.Now,
            RebootRequired: false);

        var dir = Path.Combine(Path.GetTempPath(), "WinTune-ReportTest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var logger = new JsonlLogger(Path.Combine(dir, "log.jsonl"));
            var history = new HistoryService(dir);
            var reports = new ReportService(logger, Path.Combine(dir, "reports"), history);

            var htmlPath = reports.Save(hostile);
            var html = File.ReadAllText(htmlPath);

            // No payload may survive as live markup. The assertions are about tags, not about substrings: once the
            // angle brackets are inert the report legitimately still reads "onerror=alert(2)", because it is a
            // record of what was found. Demanding the words disappear would assert data loss, not safety.
            Assert.DoesNotContain("<script>alert(", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<img src=x", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<iframe src=", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<b>bold</b>", html, StringComparison.Ordinal);

            // The text itself must still be there, encoded, so the report stays useful.
            Assert.Contains("&lt;script&gt;alert(4)&lt;/script&gt;", html, StringComparison.Ordinal);
            Assert.Contains("&lt;img src=x onerror=alert(2)&gt;", html, StringComparison.Ordinal);
            Assert.Contains("&lt;iframe src=javascript:alert(5)&gt;&lt;/iframe&gt;", html, StringComparison.Ordinal);
            Assert.Contains("&amp; &quot;quotes&quot;", html, StringComparison.Ordinal);
            Assert.Contains("&quot;", html, StringComparison.Ordinal);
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
