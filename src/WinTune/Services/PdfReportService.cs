using System.Text;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// Renders an executive PDF report from an operation result: a cover block, the summary, the findings and an
/// appendix of the audit stream.
/// </summary>
/// <remarks>
/// Written by hand against the base-14 fonts so the application keeps its "no third-party runtime dependency"
/// property. The PDF is generated from the same <see cref="OperationResult"/> the JSON and HTML reports use, so
/// the three formats cannot disagree about what happened.
/// </remarks>
public sealed class PdfReportService
{
    private const int MaxAppendixEvents = 400;

    private readonly string _directory;
    private readonly JsonlLogger _logger;

    public PdfReportService(string directory, JsonlLogger logger)
    {
        _directory = directory;
        _logger = logger;
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Builds the PDF and returns the file path.</summary>
    public OperationResult Save(OperationResult result)
    {
        var path = Path.Combine(_directory, $"WinTune-PDF-{result.OperationId}.pdf");
        var ctx = new OperationContext("PDF executive report", _logger);
        try
        {
            var bytes = Render(result);
            File.WriteAllBytes(path, bytes);
            ctx.Find(DiagnosticSeverity.Success, "PDF report written",
                $"{CleanupService.FormatBytes(bytes.Length)} to {path}.",
                "The PDF contains the same findings as the JSON and HTML reports.");
            return ctx.Complete(OperationResultKind.Completed, $"PDF report written to {path}.", reclaimedBytes: null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.Error("PDF report could not be written", ex, new { path });
            ctx.Find(DiagnosticSeverity.Error, "PDF report failed", ex.Message);
            return ctx.Complete(OperationResultKind.Failed, $"The PDF report could not be written: {ex.Message}");
        }
    }

    /// <summary>Renders the report to PDF bytes. Exposed for tests, which assert the file structure.</summary>
    public byte[] Render(OperationResult result)
    {
        var doc = new PdfDocument();
        RenderCover(doc, result);
        RenderSummary(doc, result);
        RenderFindings(doc, result);
        RenderAppendix(doc, result);
        return doc.ToBytes();
    }

    private static void RenderCover(PdfDocument doc, OperationResult result)
    {
        doc.Heading("WinTune");
        doc.Text("Windows Diagnostics, Repair & Maintenance", 12, 0, 400);
        doc.Spacer(10);
        doc.Text(result.Name, 16);
        doc.Field("Result", result.Kind.ToString());
        doc.Field("Operation ID", result.OperationId);
        doc.Field("Machine", Environment.MachineName);
        doc.Field("Started", result.Started.ToString("yyyy-MM-dd HH:mm:ss zzz"));
        doc.Field("Completed", result.Completed.ToString("yyyy-MM-dd HH:mm:ss zzz"));
        doc.Field("Duration", $"{result.Duration.TotalSeconds:0.0} seconds");
        doc.Field("Report generated", DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
        doc.Spacer(6);
        doc.Text("Generated locally by WinTune. No data left this machine.", 9);
    }

    private static void RenderSummary(PdfDocument doc, OperationResult result)
    {
        doc.SubHeading("Executive Summary");
        doc.Text(result.Summary);

        var errors = result.Findings.Count(f => f.Severity == DiagnosticSeverity.Error);
        var warnings = result.Findings.Count(f => f.Severity == DiagnosticSeverity.Warning);
        var successes = result.Findings.Count(f => f.Severity == DiagnosticSeverity.Success);

        doc.Spacer(4);
        doc.Field("Errors", errors.ToString());
        doc.Field("Warnings", warnings.ToString());
        doc.Field("Confirmations", successes.ToString());
        doc.Field("Reboot required", result.RebootRequired ? "Yes" : "No");
        doc.Field("Reclaimed space", result.ReclaimedBytes.HasValue ? CleanupService.FormatBytes(result.ReclaimedBytes.Value) : "Not applicable");
    }

    private static void RenderFindings(PdfDocument doc, OperationResult result)
    {
        doc.SubHeading("Diagnostic Findings");
        if (result.Findings.Count == 0)
        {
            doc.Text("No issues or anomalies were identified during this operation.");
            return;
        }

        foreach (var finding in result.Findings)
        {
            doc.Text($"{finding.Severity.ToString().ToUpperInvariant()} - {finding.Title}", 10, 0, 700);
            doc.Text(finding.Detail, 9.5, 12);
            if (!string.IsNullOrWhiteSpace(finding.Recommendation))
                doc.Text($"Recommendation: {finding.Recommendation}", 9.5, 12);
            doc.Spacer(4);
        }
    }

    private static void RenderAppendix(PdfDocument doc, OperationResult result)
    {
        doc.SubHeading("Appendix: Operation Audit Stream");
        if (result.Events.Count == 0)
        {
            doc.Text("This operation recorded no events.");
            return;
        }

        var shown = result.Events.Count <= MaxAppendixEvents
            ? result.Events.ToArray()
            : result.Events.Take(MaxAppendixEvents).ToArray();
        var sb = new StringBuilder();
        foreach (var evt in shown)
        {
            sb.Append(evt.Timestamp.ToString("HH:mm:ss.fff")).Append("  [")
              .Append(evt.Severity).Append("] ").Append(evt.Message).Append('\n');
        }
        if (shown.Length < result.Events.Count)
            sb.Append($"... {result.Events.Count - shown.Length} further event(s) omitted to keep this appendix readable. The JSON report contains every event.");

        doc.Text(sb.ToString(), 8.5);
    }
}