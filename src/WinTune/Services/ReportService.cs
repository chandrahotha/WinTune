using System.Text;
using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class ReportService
{
    /// <summary>
    /// The running build's version, read once from the assembly so a report can never claim a different
    /// version than the binary that produced it.
    /// </summary>
    internal static string AppVersion { get; } =
        typeof(ReportService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private readonly JsonlLogger _logger;
    private readonly string _directory;
    private readonly HistoryService _history;
    private readonly ReportNarrativeService? _narratives;

    public ReportService(JsonlLogger logger, string directory, HistoryService history, ReportNarrativeService? narratives = null)
    {
        _logger = logger;
        _directory = directory;
        _history = history;
        _narratives = narratives;
        Directory.CreateDirectory(_directory);
    }

    /// <summary>
    /// File-name prefixes that identify a file WinTune wrote into its reports directory.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This list is the boundary on the prune below, and it exists because the reports directory became
    /// user-selectable. Deleting by extension alone would delete a user's own JSON, notes and log files the
    /// day they pointed the setting at a folder that already held them — which is the opposite of what a
    /// settings screen is for.
    /// </para>
    /// <para>
    /// A file that does not match is left alone and its presence is not an error: a foreign file in a WinTune
    /// folder is the user's business, not a defect to repair. The prune only reclaims what the previous report
    /// family would otherwise accumulate. One member of this list is explicitly spared by the prune:
    /// <see cref="ManifestFileName"/> is signed on demand and read back later, so deleting it on every save
    /// would break signed-report verification.
    /// </para>
    /// </remarks>
    private static readonly string[] OwnedReportPrefixes =
    [
        "latest-report.",
        "report-manifest.json",
        "WinTune-Report-",
        "WinTune-PDF-",
        "WinTune-Baseline-",
        "evidence-",
        "benchmark-",
        "history-export.",
    ];

    /// <summary>
    /// Writes the JSON, HTML and TXT report, and records the run.
    /// </summary>
    /// <remarks>
    /// The five-question narrative is composed here rather than left to a caller, because "which report remembers
    /// to explain itself" is not a property a caller should have to remember. The state this replaces is exactly
    /// that: the service existed, AGENTS.md named the five-question report a never-gated sacred rule, and nothing
    /// invoked it.
    /// </remarks>
    public string Save(OperationResult result)
    {
        PrunePreviousReports();
        var baseName = Path.Combine(_directory, "latest-report");
        var jsonPath = baseName + ".json";
        var htmlPath = baseName + ".html";
        var txtPath = baseName + ".txt";
        var options = new JsonSerializerOptions { WriteIndented = true };
        var narrative = SafeNarrative(result);
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(result, options), Encoding.UTF8);
        File.WriteAllText(htmlPath, RenderHtml(result, narrative), Encoding.UTF8);
        File.WriteAllText(txtPath, RenderText(result, narrative), Encoding.UTF8);
        _history.Record(result);
        _logger.Info("Latest operation report saved", new { jsonPath, htmlPath, txtPath, narrative = narrative is not null });
        return htmlPath;
    }

    /// <summary>
    /// Composes the five answers, or returns null when the composer is unavailable.
    /// </summary>
    /// <remarks>
    /// A failure here costs the explanation, never the report: a report that cannot be written is a far worse
    /// outcome than one without its five summary lines, and the operation has already completed.
    /// </remarks>
    private ReportNarrative? SafeNarrative(OperationResult result)
    {
        if (_narratives is null) return null;
        try
        {
            return _narratives.Compose(result);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Warn("The five-question report narrative could not be composed", new { error = ex.Message });
            return null;
        }
    }

    /// <summary>
    /// Reclaims the previous report family, touching only files WinTune itself wrote.
    /// </summary>
    /// <remarks>
    /// Matched on name, never on extension. Anything else in the directory — a note, a log from another tool,
    /// a manifest from a newer build — is left exactly as it is.
    /// </remarks>
    private void PrunePreviousReports()
    {
        try
        {
            if (!Directory.Exists(_directory)) return;
            foreach (var file in Directory.EnumerateFiles(_directory))
            {
                var name = Path.GetFileName(file);
                if (!IsOwnedReportFile(name)) continue;
                // The manifest is a family member but never a prune target: it is signed on demand by the
                // reporting-certificate flow and read back later by Verify. Deleting it on the next save
                // turned a signed bundle's verification into "No manifest" with nothing the user did wrong.
                if (name.Equals(ManifestFileName, StringComparison.OrdinalIgnoreCase)) continue;

                try { File.Delete(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.Warn("Could not delete a previous report", new { file, error = ex.Message });
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("Failed to prune previous reports", new { error = ex.Message });
        }
    }

    /// <summary>The name of the signed report manifest, which the prune must never delete.</summary>
    internal const string ManifestFileName = "report-manifest.json";

    /// <summary>True when the name belongs to a family this service recognises as its own output.</summary>
    internal static bool IsOwnedReportFile(string fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return false;
        return OwnedReportPrefixes.Any(prefix =>
            fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public void OpenReportsFolder() => OpenFolder(_directory);
    public void OpenDataFolder(string root) => OpenFolder(root);
    public IReadOnlyList<OperationHistoryEntry> ReadHistory(int limit = 50) => _history.Read(limit);

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true,
                WorkingDirectory = Environment.SystemDirectory
            };
            using var process = System.Diagnostics.Process.Start(psi);
            if (process is null)
            {
                _logger.Warn("Process.Start returned null when opening folder", new { path });
            }
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            _logger.Warn("Failed to open folder (Win32Exception)", new { path, error = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.Warn("Unexpected error opening folder", new { path, error = ex.Message });
        }
    }

    private static string RenderText(OperationResult result, ReportNarrative? narrative = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("================================================================================");
        sb.AppendLine("                     WINTUNE BY DIGI TRACKS - AUDIT REPORT                       ");
        sb.AppendLine("================================================================================");
        sb.AppendLine($"Operation : {result.Name}");
        sb.AppendLine($"ID        : {result.OperationId}");
        sb.AppendLine($"Result    : {result.Kind}");
        sb.AppendLine($"Started   : {result.Started:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"Completed : {result.Completed:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"Duration  : {result.Duration}");
        sb.AppendLine($"Reboot Req: {result.RebootRequired}");
        if (result.ReclaimedBytes.HasValue) sb.AppendLine($"Reclaimed : {CleanupService.FormatBytes(result.ReclaimedBytes.Value)}");
        sb.AppendLine($"Summary   : {result.Summary}");
        sb.AppendLine();

        if (narrative is not null)
        {
            // The five questions, first, because a report whose reader has to reach the end to learn whether
            // anything worked is a log rather than an explanation.
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine("WHAT THIS OPERATION DID");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine($"What was wrong  : {narrative.WhatWasWrong}");
            sb.AppendLine($"Why it mattered : {narrative.WhyItMattered}");
            sb.AppendLine($"What changed    : {narrative.WhatChanged}");
            sb.AppendLine($"Did it work     : {narrative.DidItWork}");
            sb.AppendLine($"What next       : {narrative.WhatNext}");
            sb.AppendLine();
        }

        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine("DIAGNOSTIC FINDINGS");
        sb.AppendLine("--------------------------------------------------------------------------------");
        if (result.Findings.Count == 0)
        {
            sb.AppendLine("No issues or anomalies identified during this operation.");
        }
        else
        {
            foreach (var f in result.Findings)
            {
                sb.AppendLine($"[{f.Severity.ToString().ToUpperInvariant()}] {f.Title}");
                sb.AppendLine($"  Detail: {f.Detail}");
                if (!string.IsNullOrWhiteSpace(f.Recommendation))
                    sb.AppendLine($"  Recommendation: {f.Recommendation}");
                sb.AppendLine();
            }
        }
        sb.AppendLine();
        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine("TELEMETRY & EVENT LOG");
        sb.AppendLine("--------------------------------------------------------------------------------");
        foreach (var e in result.Events) sb.AppendLine($"{e.Timestamp:HH:mm:ss.fff} [{e.Severity}] {e.Message}");
        sb.AppendLine();
        sb.AppendLine("================================================================================");
        sb.AppendLine($"Report generated by WinTune v{AppVersion} • Digi Tracks");
        sb.AppendLine("================================================================================");
        return sb.ToString();
    }

    private static string RenderHtml(OperationResult result, ReportNarrative? narrative = null)
    {
        var sb = new StringBuilder();
        var statusColor = result.Kind switch
        {
            OperationResultKind.Fixed or OperationResultKind.Completed => "#2DD4BF",
            OperationResultKind.Information => "#38BDF8",
            OperationResultKind.UserActionRequired => "#F59E0B",
            _ => "#EF4444"
        };
        var statusBg = result.Kind switch
        {
            OperationResultKind.Fixed or OperationResultKind.Completed => "rgba(45, 212, 191, 0.12)",
            OperationResultKind.Information => "rgba(56, 189, 248, 0.12)",
            OperationResultKind.UserActionRequired => "rgba(245, 158, 11, 0.12)",
            _ => "rgba(239, 68, 68, 0.12)"
        };

        sb.Append("<!doctype html><html lang='en'><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'>");
        sb.Append($"<title>WinTune Audit: {E(result.Name)} - Digi Tracks</title>");
        sb.Append("<style>");
        sb.Append("* { box-sizing: border-box; margin: 0; padding: 0; }");
        sb.Append("body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif; background: #0A0E1A; color: #E2E8F0; line-height: 1.5; padding: 32px 20px; }");
        sb.Append(".container { max-width: 1040px; margin: 0 auto; background: #111827; border: 1px solid #1E293B; border-radius: 16px; overflow: hidden; box-shadow: 0 20px 40px rgba(0,0,0,0.5); }");
        sb.Append(".header { background: linear-gradient(135deg, #131E35 0%, #0F172A 100%); padding: 32px; border-bottom: 1px solid #1E293B; display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 16px; }");
        sb.Append(".brand-wrap { display: flex; align-items: center; gap: 16px; }");
        sb.Append(".brand-title { font-size: 24px; font-weight: 800; color: #FFFFFF; letter-spacing: -0.5px; }");
        sb.Append(".brand-badge { background: #0E2A24; border: 1px solid #1A4D40; color: #2DD4BF; font-size: 11px; font-weight: 700; padding: 3px 8px; border-radius: 6px; letter-spacing: 0.5px; text-transform: uppercase; }");
        sb.Append(".brand-sub { font-size: 13px; color: #94A3B8; margin-top: 2px; }");
        sb.Append(".report-badge { padding: 6px 14px; border-radius: 9999px; font-weight: 700; font-size: 13px; text-transform: uppercase; letter-spacing: 0.5px; }");
        sb.Append(".content { padding: 32px; }");
        sb.Append(".kpi-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(220px, 1fr)); gap: 16px; margin-bottom: 32px; }");
        sb.Append(".kpi-card { background: #172238; border: 1px solid #23324C; border-radius: 12px; padding: 18px; }");
        sb.Append(".kpi-label { font-size: 11px; font-weight: 700; color: #94A3B8; text-transform: uppercase; letter-spacing: 0.5px; margin-bottom: 6px; }");
        sb.Append(".kpi-value { font-size: 20px; font-weight: 800; color: #FFFFFF; word-break: break-all; }");
        sb.Append(".section-title { font-size: 16px; font-weight: 700; color: #F8FAFC; margin: 28px 0 14px; display: flex; align-items: center; gap: 8px; }");
        sb.Append(".section-title::before { content: ''; width: 4px; height: 16px; background: #2DD4BF; border-radius: 2px; }");
        sb.Append(".summary-box { background: #162032; border: 1px solid #24344E; border-radius: 10px; padding: 16px 20px; margin-bottom: 24px; font-size: 14px; color: #CBD5E1; }");
        sb.Append(".finding-card { background: #141E30; border: 1px solid #1E2D44; border-left: 4px solid #38BDF8; border-radius: 8px; padding: 16px; margin-bottom: 12px; }");
        sb.Append(".finding-card.Error { border-left-color: #EF4444; background: rgba(239, 68, 68, 0.05); }");
        sb.Append(".finding-card.Warning { border-left-color: #F59E0B; background: rgba(245, 158, 11, 0.05); }");
        sb.Append(".finding-card.Success { border-left-color: #10B981; background: rgba(16, 185, 129, 0.05); }");
        sb.Append(".finding-header { display: flex; justify-content: space-between; align-items: baseline; margin-bottom: 6px; }");
        sb.Append(".finding-title { font-size: 14px; font-weight: 700; color: #F1F5F9; }");
        sb.Append(".finding-sev { font-size: 10px; font-weight: 800; text-transform: uppercase; padding: 2px 6px; border-radius: 4px; }");
        sb.Append(".sev-Error { background: #3B1216; color: #EF4444; }");
        sb.Append(".sev-Warning { background: #3A2A0B; color: #F59E0B; }");
        sb.Append(".sev-Success { background: #0E2B1F; color: #10B981; }");
        sb.Append(".sev-Info { background: #10263E; color: #38BDF8; }");
        sb.Append(".finding-detail { font-size: 13px; color: #94A3B8; margin-bottom: 8px; }");
        sb.Append(".finding-rec { font-size: 12px; color: #F59E0B; background: rgba(245, 158, 11, 0.08); padding: 8px 12px; border-radius: 6px; border: 1px solid rgba(245, 158, 11, 0.2); }");
        sb.Append(".empty-findings { padding: 20px; text-align: center; color: #10B981; background: rgba(16, 185, 129, 0.08); border-radius: 8px; border: 1px solid rgba(16, 185, 129, 0.2); font-weight: 600; font-size: 13px; }");
        sb.Append(".console-wrap { background: #090D16; border: 1px solid #1E293B; border-radius: 10px; padding: 16px; font-family: 'Consolas', 'Courier New', monospace; font-size: 11.5px; max-height: 380px; overflow-y: auto; }");
        sb.Append(".console-row { margin-bottom: 4px; white-space: pre-wrap; word-break: break-all; }");
        sb.Append(".c-time { color: #64748B; margin-right: 8px; }");
        sb.Append(".c-sev { font-weight: 700; margin-right: 8px; }");
        sb.Append(".c-Info { color: #38BDF8; } .c-Success { color: #2DD4BF; } .c-Warning { color: #F59E0B; } .c-Error { color: #EF4444; }");
        sb.Append(".c-msg { color: #E2E8F0; }");
        sb.Append(".footer { background: #0C1220; padding: 24px 32px; border-top: 1px solid #1E293B; display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 12px; font-size: 12px; color: #64748B; }");
        sb.Append(".footer-brand { color: #2DD4BF; font-weight: 700; }");
        sb.Append("@media print { body { background: #fff; color: #000; padding: 0; } .container { border: none; box-shadow: none; } .console-wrap { max-height: none; } }");
        sb.Append("</style></head><body>");

        // Container start
        sb.Append("<div class='container'>");

        // Header
        sb.Append("<div class='header'>");
        sb.Append("<div class='brand-wrap'>");
        sb.Append("<svg width='40' height='40' viewBox='0 0 40 40' fill='none' xmlns='http://www.w3.org/2000/svg'><rect width='40' height='40' rx='10' fill='#172238'/><circle cx='20' cy='20' r='13' stroke='#2DD4BF' stroke-width='2' stroke-dasharray='4 2'/><path d='M13 20L18 25L27 15' stroke='#2DD4BF' stroke-width='2.5' stroke-linecap='round' stroke-linejoin='round'/></svg>");
        sb.Append("<div>");
        sb.Append("<div style='display:flex;align-items:center;gap:10px;'><span class='brand-title'>WinTune</span><span class='brand-badge'>BY DIGI TRACKS</span></div>");
        sb.Append("<div class='brand-sub'>Windows Diagnostics, Repair &amp; Maintenance Audit</div>");
        sb.Append("</div></div>");
        sb.Append($"<div class='report-badge' style='background:{statusBg};color:{statusColor};border:1px solid {statusColor};'>{E(result.Kind.ToString())}</div>");
        sb.Append("</div>");

        // Content
        sb.Append("<div class='content'>");

        // KPIs
        var reclaimedStr = result.ReclaimedBytes.HasValue ? CleanupService.FormatBytes(result.ReclaimedBytes.Value) : "—";
        sb.Append("<div class='kpi-grid'>");
        sb.Append($"<div class='kpi-card'><div class='kpi-label'>Target Operation</div><div class='kpi-value'>{E(result.Name)}</div></div>");
        sb.Append($"<div class='kpi-card'><div class='kpi-label'>Reclaimed Space</div><div class='kpi-value' style='color:#2DD4BF;'>{E(reclaimedStr)}</div></div>");
        sb.Append($"<div class='kpi-card'><div class='kpi-label'>Duration</div><div class='kpi-value'>{result.Duration.TotalSeconds:0.0}s</div></div>");
        sb.Append($"<div class='kpi-card'><div class='kpi-label'>Reboot Required</div><div class='kpi-value' style='color:{(result.RebootRequired ? "#F59E0B" : "#2DD4BF")};'>{(result.RebootRequired ? "YES" : "NO")}</div></div>");
        sb.Append("</div>");

        // Summary
        sb.Append("<div class='section-title'>Executive Summary</div>");
        sb.Append($"<div class='summary-box'>{E(result.Summary)}</div>");

        // The five questions, directly under the summary. Every interpolated value is escaped by E, exactly
        // as the rest of this template is: the narrative is composed from finding text, and finding text is
        // not assumed to be free of markup.
        if (narrative is not null)
        {
            sb.Append("<div class='section-title'>What This Operation Did</div>");
            sb.Append("<div class='summary-box'>");
            sb.Append($"<p style='margin:0 0 8px'><strong>What was wrong:</strong> {E(narrative.WhatWasWrong)}</p>");
            sb.Append($"<p style='margin:0 0 8px'><strong>Why it mattered:</strong> {E(narrative.WhyItMattered)}</p>");
            sb.Append($"<p style='margin:0 0 8px'><strong>What changed:</strong> {E(narrative.WhatChanged)}</p>");
            sb.Append($"<p style='margin:0 0 8px'><strong>Did it work:</strong> {E(narrative.DidItWork)}</p>");
            sb.Append($"<p style='margin:0'><strong>What next:</strong> {E(narrative.WhatNext)}</p>");
            sb.Append("</div>");
        }

        // Findings
        sb.Append("<div class='section-title'>Diagnostic Findings</div>");
        if (result.Findings.Count == 0)
        {
            sb.Append("<div class='empty-findings'>✓ No critical anomalies or findings detected during this operation.</div>");
        }
        else
        {
            foreach (var f in result.Findings)
            {
                var sev = f.Severity.ToString();
                sb.Append($"<div class='finding-card {sev}'>");
                sb.Append("<div class='finding-header'>");
                sb.Append($"<span class='finding-title'>{E(f.Title)}</span>");
                sb.Append($"<span class='finding-sev sev-{sev}'>{sev}</span>");
                sb.Append("</div>");
                sb.Append($"<div class='finding-detail'>{E(f.Detail)}</div>");
                if (!string.IsNullOrWhiteSpace(f.Recommendation))
                {
                    sb.Append($"<div class='finding-rec'>💡 <b>Recommendation:</b> {E(f.Recommendation!)}</div>");
                }
                sb.Append("</div>");
            }
        }

        // Local activity stream. The product collects no telemetry; this is the operation's own audit record.
        sb.Append("<div class='section-title'>Local Activity &amp; Audit Stream</div>");
        sb.Append("<div class='console-wrap'>");
        foreach (var evt in result.Events)
        {
            var s = evt.Severity.ToString();
            sb.Append($"<div class='console-row'><span class='c-time'>{evt.Timestamp:HH:mm:ss.fff}</span><span class='c-sev c-{s}'>[{s}]</span><span class='c-msg'>{E(evt.Message)}</span></div>");
        }
        sb.Append("</div>");

        sb.Append("</div>"); // content end

        // Footer
        sb.Append("<div class='footer'>");
        sb.Append($"<div>Generated on {result.Completed:yyyy-MM-dd HH:mm:ss} • OpID: {E(result.OperationId)}</div>");
        sb.Append($"<div>WinTune v{AppVersion} by <span class='footer-brand'>Digi Tracks</span></div>");
        sb.Append("</div>");

        sb.Append("</div>"); // container end
        sb.Append("</body></html>");

        return sb.ToString();
    }

    private static string E(string value) => System.Net.WebUtility.HtmlEncode(value);
}
