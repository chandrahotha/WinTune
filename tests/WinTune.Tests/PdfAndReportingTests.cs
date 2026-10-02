using System.Text;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public sealed class PdfAndReportingTests
{
    private static OperationResult SampleResult(int findings = 2, int events = 3) => new(
        "OP-TEST-0001",
        "Full system check",
        OperationResultKind.Information,
        "Full check completed: 0 error(s), 2 warning(s). No repair changes were made.",
        Enumerable.Range(1, findings).Select(i => new DiagnosticFinding(
            $"F-{i:000}",
            i % 2 == 0 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info,
            $"Finding number {i} with a reasonably long title",
            "A detail that is long enough to wrap across more than one line in a portrait A4 column so the wrapping logic is exercised.",
            "Do the recommended thing.")).ToList(),
        Enumerable.Range(1, events).Select(i => new DiagnosticEvent(
            DateTimeOffset.Now.AddSeconds(i), DiagnosticSeverity.Info, $"Event {i}: something happened (parentheses) and a \\ backslash")).ToList(),
        DateTimeOffset.Now.AddMinutes(-2),
        DateTimeOffset.Now,
        RebootRequired: true,
        ReclaimedBytes: 123_456_789);

    [Fact]
    public void Render_ProducesAValidPdfHeaderAndTrailer()
    {
        var service = new PdfReportService(Path.Combine(Path.GetTempPath(), $"wintune-pdf-{Guid.NewGuid():N}"), new WinTune.Infrastructure.JsonlLogger(Path.GetTempFileName()));

        var bytes = service.Render(SampleResult());

        var text = Encoding.Latin1.GetString(bytes);
        Assert.StartsWith("%PDF-1.4", text);
        Assert.EndsWith("%%EOF\n", text);
        Assert.Contains("trailer", text);
        Assert.Contains("startxref", text);
        Assert.Contains("xref", text);
    }

    [Fact]
    public void Render_EscapesParenthesesAndBackslashesInText()
    {
        var service = new PdfReportService(Path.Combine(Path.GetTempPath(), $"wintune-pdf-{Guid.NewGuid():N}"), new WinTune.Infrastructure.JsonlLogger(Path.GetTempFileName()));

        var bytes = service.Render(SampleResult());

        var text = Encoding.Latin1.GetString(bytes);
        // A raw unescaped bracket inside a PDF string would terminate it early and corrupt the file.
        Assert.Contains("\\(", text);
        Assert.Contains("\\)", text);
        Assert.Contains("\\\\", text);
    }

    [Fact]
    public void Render_XrefOffsetsPointAtTheirObjects()
    {
        var service = new PdfReportService(Path.Combine(Path.GetTempPath(), $"wintune-pdf-{Guid.NewGuid():N}"), new WinTune.Infrastructure.JsonlLogger(Path.GetTempFileName()));

        var bytes = service.Render(SampleResult());

        var text = Encoding.Latin1.GetString(bytes);
        var startxref = text.LastIndexOf("startxref", StringComparison.Ordinal);
        var offsetText = text[(startxref + "startxref".Length)..].Trim().Split('\n')[0].Trim();
        var offset = int.Parse(offsetText);
        Assert.Equal("xref", text.Substring(offset, 4));
    }

    [Fact]
    public void Escape_DoublesBackslashesAndBrackets()
    {
        Assert.Equal("a\\\\b", PdfDocument.Escape("a\\b"));
        Assert.Equal("\\(x\\)", PdfDocument.Escape("(x)"));
    }

    [Fact]
    public void Render_HandlesResultWithNoFindingsOrEvents()
    {
        var empty = SampleResult(findings: 0, events: 0);
        var service = new PdfReportService(Path.Combine(Path.GetTempPath(), $"wintune-pdf-{Guid.NewGuid():N}"), new WinTune.Infrastructure.JsonlLogger(Path.GetTempFileName()));

        var bytes = service.Render(empty);

        Assert.StartsWith("%PDF-1.4", Encoding.Latin1.GetString(bytes));
    }

    [Fact]
    public void Save_WritesAPdfToDiskAndReportsIt()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-pdf-{Guid.NewGuid():N}");
        try
        {
            var service = new PdfReportService(root, new WinTune.Infrastructure.JsonlLogger(Path.Combine(root, "log.jsonl")));

            var result = service.Save(SampleResult());

            Assert.Equal(OperationResultKind.Completed, result.Kind);
            var written = Directory.EnumerateFiles(root, "*.pdf").Single();
            Assert.True(new FileInfo(written).Length > 400);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void BuildDiff_DetectsResolvedAndWorsenedFindings()
    {
        var left = new OperationResult("L", "Left", OperationResultKind.Information, "",
            [
                new DiagnosticFinding("1", DiagnosticSeverity.Error, "Broken thing", "was broken"),
                new DiagnosticFinding("2", DiagnosticSeverity.Warning, "Risky thing", "was risky"),
                new DiagnosticFinding("3", DiagnosticSeverity.Info, "Only on the left", "gone")
            ], [], DateTimeOffset.Now, DateTimeOffset.Now);

        var right = new OperationResult("R", "Right", OperationResultKind.Information, "",
            [
                new DiagnosticFinding("1", DiagnosticSeverity.Success, "Broken thing", "fixed now"),
                new DiagnosticFinding("2", DiagnosticSeverity.Error, "Risky thing", "got worse"),
                new DiagnosticFinding("4", DiagnosticSeverity.Info, "Only on the right", "new")
            ], [], DateTimeOffset.Now, DateTimeOffset.Now);

        var diff = HistoryExportService.BuildDiff(left, right);

        Assert.Contains("Broken thing", diff.Resolved);
        Assert.Contains("Risky thing", diff.NewOrWorsened);
        Assert.Contains("Only on the left", diff.OnlyInLeft);
        Assert.Contains("Only on the right", diff.OnlyInRight);
        Assert.True(diff.HasChanges);
    }

    [Fact]
    public void BuildDiff_ReportsNoChangesForIdenticalFindings()
    {
        var result = SampleResult(findings: 2, events: 0);

        var diff = HistoryExportService.BuildDiff(result, result);

        Assert.False(diff.HasChanges);
        Assert.Empty(diff.Resolved);
        Assert.Empty(diff.NewOrWorsened);
    }

    [Fact]
    public void Csv_QuotesFieldsContainingSeparatorsAndQuotes()
    {
        Assert.Equal("plain", HistoryExportService.Csv("plain"));
        Assert.Equal("\"a,b\"", HistoryExportService.Csv("a,b"));
        Assert.Equal("\"say \"\"hi\"\"\"", HistoryExportService.Csv("say \"hi\""));
        Assert.Equal("\"line\nbreak\"", HistoryExportService.Csv("line\nbreak"));
        Assert.Equal("", HistoryExportService.Csv(""));
    }
}