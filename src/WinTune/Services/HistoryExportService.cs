using System.Globalization;
using System.Text;
using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>How two operation runs differ.</summary>
public sealed record HistoryDiff(
    string? LeftOperationId,
    string? RightOperationId,
    IReadOnlyList<string> OnlyInLeft,
    IReadOnlyList<string> OnlyInRight,
    IReadOnlyList<string> Resolved,
    IReadOnlyList<string> NewOrWorsened,
    string Summary)
{
    public bool HasChanges => OnlyInLeft.Count > 0 || OnlyInRight.Count > 0 || Resolved.Count > 0 || NewOrWorsened.Count > 0;
}

/// <summary>
/// Exports operation history for trend analysis and diffs two runs so a change between them is legible.
/// </summary>
/// <remarks>
/// History stays in the existing append-only JSONL store: adding a database would introduce a file format the
/// application then has to migrate and back up, and the data set is small enough that a linear read is not the
/// bottleneck. CSV export is for spreadsheets, JSON export for scripts; both are written with a stable column
/// order so a consumer can rely on it.
/// </remarks>
public sealed class HistoryExportService
{
    private readonly HistoryService _history;
    private readonly string _directory;
    private readonly JsonlLogger _logger;

    public HistoryExportService(HistoryService history, string directory, JsonlLogger logger)
    {
        _history = history;
        _directory = directory;
        _logger = logger;
        Directory.CreateDirectory(_directory);
    }

    public OperationResult ExportCsv(int limit = 1000)
    {
        var ctx = new OperationContext("Export history (CSV)", _logger);
        var entries = _history.Read(limit);
        if (entries.Count == 0)
        {
            ctx.Find(DiagnosticSeverity.Warning, "No history to export", "The local history file is empty.");
            return ctx.Complete(OperationResultKind.Information, "There is no operation history to export yet.");
        }
        try
        {
            var path = Path.Combine(_directory, "history-export.csv");
            var sb = new StringBuilder();
            sb.AppendLine("OperationId,Name,Result,Started,Completed,DurationSeconds,RebootRequired,Summary");
            foreach (var e in entries)
            {
                sb.Append(Csv(e.OperationId)).Append(',')
                  .Append(Csv(e.Name)).Append(',')
                  .Append(Csv(e.Result.ToString())).Append(',')
                  .Append(Csv(e.Started.ToString("O", CultureInfo.InvariantCulture))).Append(',')
                  .Append(Csv(e.Completed.ToString("O", CultureInfo.InvariantCulture))).Append(',')
                  .Append(Math.Round((e.Completed - e.Started).TotalSeconds, 3).ToString(CultureInfo.InvariantCulture)).Append(',')
                  .Append(e.RebootRequired ? "true" : "false").Append(',')
                  .AppendLine(Csv(e.Summary));
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            ctx.Find(DiagnosticSeverity.Success, "History exported", $"{entries.Count} row(s) written to {path}.");
            return ctx.Complete(OperationResultKind.Completed, $"Exported {entries.Count} history row(s) to CSV.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ctx.Find(DiagnosticSeverity.Error, "Export failed", ex.Message);
            return ctx.Complete(OperationResultKind.Failed, $"The CSV export failed: {ex.Message}");
        }
    }

    public OperationResult ExportJson(int limit = 1000)
    {
        var ctx = new OperationContext("Export history (JSON)", _logger);
        var entries = _history.Read(limit);
        try
        {
            var path = Path.Combine(_directory, "history-export.json");
            File.WriteAllText(path, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
            ctx.Find(DiagnosticSeverity.Success, "History exported", $"{entries.Count} entry/entries written to {path}.");
            return ctx.Complete(OperationResultKind.Completed, $"Exported {entries.Count} history entry/entries to JSON.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ctx.Find(DiagnosticSeverity.Error, "Export failed", ex.Message);
            return ctx.Complete(OperationResultKind.Failed, $"The JSON export failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Compares the findings of two runs by title, which is the stable identity of a finding across runs.
    /// </summary>
    public OperationResult DiffReports(string leftJsonPath, string rightJsonPath)
    {
        var ctx = new OperationContext("Compare reports", _logger);
        OperationResult? left;
        OperationResult? right;
        try
        {
            left = ReadReport(leftJsonPath);
            right = ReadReport(rightJsonPath);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            ctx.Find(DiagnosticSeverity.Error, "Report unreadable", ex.Message);
            return ctx.Complete(OperationResultKind.Failed, $"A report could not be read: {ex.Message}");
        }

        if (left is null || right is null)
        {
            ctx.Find(DiagnosticSeverity.Error, "Report missing", "Both a left and a right report are required.");
            return ctx.Complete(OperationResultKind.Failed, "Both reports must exist to be compared.");
        }

        var diff = BuildDiff(left, right);
        foreach (var title in diff.NewOrWorsened) ctx.Find(DiagnosticSeverity.Warning, "New or worse", title);
        foreach (var title in diff.Resolved) ctx.Find(DiagnosticSeverity.Success, "Resolved since the left run", title);
        foreach (var title in diff.OnlyInLeft) ctx.Log(DiagnosticSeverity.Info, $"Only in the left run: {title}");
        foreach (var title in diff.OnlyInRight) ctx.Log(DiagnosticSeverity.Info, $"Only in the right run: {title}");

        ctx.Find(DiagnosticSeverity.Info, "Comparison", diff.Summary);
        return ctx.Complete(OperationResultKind.Information, diff.Summary);
    }

    /// <summary>Builds the diff. Pure, so the comparison logic can be asserted without touching the filesystem.</summary>
    internal static HistoryDiff BuildDiff(OperationResult left, OperationResult right)
    {
        var leftFindings = left.Findings.ToDictionary(f => f.Title, f => SeverityRank.Of(f.Severity), StringComparer.OrdinalIgnoreCase);
        var rightFindings = right.Findings.ToDictionary(f => f.Title, f => SeverityRank.Of(f.Severity), StringComparer.OrdinalIgnoreCase);

        var onlyInLeft = leftFindings.Keys.Where(k => !rightFindings.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var onlyInRight = rightFindings.Keys.Where(k => !leftFindings.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        // Lower rank is better, so a drop is a resolution and a rise is a regression.
        var resolved = leftFindings.Where(kv => rightFindings.ContainsKey(kv.Key) && rightFindings[kv.Key] < kv.Value)
            .Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var worse = rightFindings.Where(kv => leftFindings.ContainsKey(kv.Key) && kv.Value > leftFindings[kv.Key])
            .Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();

        var summary = $"{left.Name} vs {right.Name}: {resolved.Count} resolved, {worse.Count} new or worse, {onlyInLeft.Count} only in the first run, {onlyInRight.Count} only in the second.";
        return new HistoryDiff(left.OperationId, right.OperationId, onlyInLeft, onlyInRight, resolved, worse, summary);
    }

    private static OperationResult? ReadReport(string path)
    {
        if (!File.Exists(path)) return null;
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<OperationResult>(json);
    }

    /// <summary>RFC 4180 quoting: a field is quoted when it contains a comma, quote, or line break.</summary>
    internal static string Csv(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var needsQuoting = value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r');
        if (!needsQuoting) return value;
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}