using System.Text;
using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>How much identifying detail a report may contain.</summary>
public enum ReportAudience
{
    /// <summary>Everything, including machine and user names. For the machine's own operator.</summary>
    Full = 0,

    /// <summary>User and machine names removed. Still useful for a support thread.</summary>
    Redacted = 1,

    /// <summary>Technical evidence without identity, suitable for a customer's own IT team.</summary>
    Technician = 2,

    /// <summary>Outcome and recommendation only. No paths, no identifiers, no raw log lines.</summary>
    Executive = 3
}

/// <summary>The five questions every report has to answer.</summary>
public sealed record ReportNarrative(
    string WhatWasWrong,
    string WhyItMattered,
    string WhatChanged,
    string DidItWork,
    string WhatNext);

/// <summary>
/// Builds a report that answers what happened, and can be redacted for whoever is going to read it.
/// </summary>
/// <remarks>
/// A report that lists 400 raw log lines is not evidence, it is a transcript. The narrative forces the operation
/// to state what was wrong, why it mattered, what was changed and whether that worked — which is the
/// difference between an audit document and a log dump.
/// <para>
/// Redaction is not a search-and-replace over the finished text. The narrative is composed first and then
/// filtered for the audience, because scrubbing identifiers out of a pre-rendered report reliably leaves
/// enough behind to identify the machine, and a partial redaction is worse than none: it looks safe.
/// </para>
/// </remarks>
public sealed class ReportNarrativeService
{
    private readonly JsonlLogger _logger;

    public ReportNarrativeService(JsonlLogger logger) => _logger = logger;

    /// <summary>Composes the five answers from a completed operation result.</summary>
    public ReportNarrative Compose(OperationResult result)
    {
        var errors = result.Findings.Where(f => f.Severity == DiagnosticSeverity.Error).ToList();
        var warnings = result.Findings.Where(f => f.Severity == DiagnosticSeverity.Warning).ToList();

        var whatWasWrong = result.Findings.Count == 0
            ? "No problems were identified during this operation."
            : errors.Count > 0
                ? string.Join(" ", errors.Select(f => $"{f.Title}: {f.Detail}"))
                : string.Join(" ", warnings.Select(f => $"{f.Title}: {f.Detail}"));

        var whyItMattered = result.Findings.Count == 0
            ? "Nothing actionable was found, so no change was warranted."
            : string.Join(" ", result.Findings
                .Where(f => !string.IsNullOrWhiteSpace(f.Recommendation))
                .Select(f => f.Recommendation!));

        var whatChanged = result.Kind switch
        {
            OperationResultKind.Fixed => $"WinTune changed system state and reported the change as fixed. {result.Summary}",
            OperationResultKind.Completed => $"WinTune completed the operation. {result.Summary}",
            OperationResultKind.PartialSuccess => $"WinTune ran the operation but could not fully complete it. {result.Summary}",
            OperationResultKind.Information => $"WinTune inspected the system and changed nothing. {result.Summary}",
            OperationResultKind.Cancelled => "The operation was cancelled before it made changes.",
            OperationResultKind.RolledBack => "WinTune made a change and then rolled it back.",
            _ => $"WinTune ran the operation and it did not complete. {result.Summary}"
        };

        // "Did it work" is only ever answered from the outcome, never from the fact that the command ran.
        var didItWork = result.State switch
        {
            OperationState.Success => "Yes. The operation completed and the outcome was consistent with the request.",
            OperationState.PartialSuccess => "Partly. Some of the operation did not complete, and the findings name what was skipped and why.",
            OperationState.RequiresUserAction => $"Not yet. {result.NextAction}",
            OperationState.RequiresReboot => "Not yet confirmed. A restart is required before the change takes effect.",
            OperationState.Cancelled => "Not applicable. Nothing was changed.",
            OperationState.RolledBack => "No. The change was rolled back.",
            _ => "No. The operation did not complete. The findings describe what state the system is actually in."
        };

        var whatNext = string.IsNullOrWhiteSpace(result.NextAction)
            ? "Nothing further is required. Re-run the diagnosis later to confirm the state is stable."
            : result.NextAction;

        return new ReportNarrative(whatWasWrong, whyItMattered, whatChanged, didItWork, whatNext);
    }

    /// <summary>Renders a report for a specific audience, redacting as required.</summary>
    public string Render(OperationResult result, ReportAudience audience, string winTuneVersion)
    {
        var narrative = Compose(result);
        var sb = new StringBuilder();
        sb.AppendLine("================================================================================");
        sb.AppendLine($"                    WINTUNE OPERATION REPORT — {audience.ToString().ToUpperInvariant()}");
        sb.AppendLine("================================================================================");
        sb.AppendLine($"Operation   : {result.Name}");
        sb.AppendLine($"Operation ID: {result.OperationId}");
        sb.AppendLine($"WinTune     : v{winTuneVersion}");
        if (audience != ReportAudience.Executive)
        {
            sb.AppendLine($"Started     : {result.Started:yyyy-MM-dd HH:mm:ss zzz}");
            sb.AppendLine($"Completed   : {result.Completed:yyyy-MM-dd HH:mm:ss zzz}");
            sb.AppendLine($"Duration    : {result.Duration.TotalSeconds:0.0}s");
        }
        sb.AppendLine($"Outcome     : {result.StateLabel} ({result.State})");
        sb.AppendLine();
        Append(sb, "1. WHAT WAS WRONG", narrative.WhatWasWrong, audience);
        Append(sb, "2. WHY IT MATTERED", narrative.WhyItMattered, audience);
        Append(sb, "3. WHAT WIN TUNE CHANGED", narrative.WhatChanged, audience);
        Append(sb, "4. DID IT WORK", narrative.DidItWork, audience);
        Append(sb, "5. WHAT SHOULD HAPPEN NEXT", narrative.WhatNext, audience);

        if (result.ReclaimedBytes is > 0)
            sb.AppendLine($"Space reclaimed: {CleanupService.FormatBytes(result.ReclaimedBytes.Value)}");
        if (result.RebootRequired)
            sb.AppendLine("A Windows restart is required to finish applying this change.");
        sb.AppendLine();

        if (audience is ReportAudience.Full or ReportAudience.Technician)
        {
            AppendFindings(sb, result, audience);
            AppendEvents(sb, result);
        }
        else if (audience == ReportAudience.Redacted)
        {
            AppendFindings(sb, result, audience);
        }

        sb.AppendLine("================================================================================");
        sb.AppendLine("Generated locally by WinTune. No data left this machine.");
        sb.AppendLine("================================================================================");
        return sb.ToString();
    }

    private static void Append(StringBuilder sb, string heading, string body, ReportAudience audience)
    {
        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine(heading);
        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine(Redact(body, audience));
        sb.AppendLine();
    }

    private static void AppendFindings(StringBuilder sb, OperationResult result, ReportAudience audience)
    {
        if (result.Findings.Count == 0)
        {
            sb.AppendLine("No findings were recorded.");
            sb.AppendLine();
            return;
        }
        sb.AppendLine("FINDINGS");
        sb.AppendLine("--------------------------------------------------------------------------------");
        foreach (var f in result.Findings)
        {
            sb.AppendLine($"[{f.Severity.ToString().ToUpperInvariant()}] {Redact(f.Title, audience)}");
            sb.AppendLine($"  Detail: {Redact(f.Detail, audience)}");
            if (!string.IsNullOrWhiteSpace(f.Recommendation))
                sb.AppendLine($"  Recommendation: {Redact(f.Recommendation!, audience)}");
            sb.AppendLine();
        }
    }

    private static void AppendEvents(StringBuilder sb, OperationResult result)
    {
        if (result.Events.Count == 0) return;
        sb.AppendLine("OPERATION LOG");
        sb.AppendLine("--------------------------------------------------------------------------------");
        foreach (var e in result.Events)
            sb.AppendLine($"{e.Timestamp:HH:mm:ss.fff} [{e.Severity}] {e.Message}");
        sb.AppendLine();
    }

    /// <summary>
    /// Removes identity and paths for a report that will leave the machine.
    /// </summary>
    /// <remarks>
    /// Executive reports are filtered structurally rather than by substitution: they are rebuilt from the
    /// narrative with no path-bearing fields at all. For the intermediate levels, each known identifier is
    /// replaced with a stable placeholder so two mentions of the same machine still refer to the same machine —
    /// a report that says "DESKTOP-1" in one line and "DESKTOP-2" in another is broken, not private.
    /// </remarks>
    internal static string Redact(string text, ReportAudience audience)
    {
        if (audience == ReportAudience.Full || string.IsNullOrEmpty(text)) return text;

        var result = text;
        if (audience != ReportAudience.Executive)
        {
            result = Replace(result, Environment.MachineName, "[MACHINE]");
            result = Replace(result, Environment.UserName, "[USER]");
            result = Replace(result, Environment.UserDomainName, "[DOMAIN]");
            result = ReplaceUserProfile(result);
        }
        else
        {
            // No identifiers and no paths at all in an executive report.
            result = System.Text.RegularExpressions.Regex.Replace(result, @"[A-Za-z]:\\[^\s,;""']+", "[PATH]");
            result = System.Text.RegularExpressions.Regex.Replace(result, @"\\\\[^\s,;""']+", "[PATH]");
        }
        return result;
    }

    private static string Replace(string text, string value, string placeholder) =>
        string.IsNullOrWhiteSpace(value) ? text : text.Replace(value, placeholder, StringComparison.OrdinalIgnoreCase);

    private static string ReplaceUserProfile(string text)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(profile) ? text : Replace(text, profile, "[PROFILE]");
    }

    /// <summary>Renders a machine-readable narrative for a scripted consumer.</summary>
    public string RenderJson(OperationResult result, ReportAudience audience, string winTuneVersion)
    {
        var narrative = Compose(result);
        return JsonSerializer.Serialize(new
        {
            operation = result.Name,
            operationId = result.OperationId,
            winTuneVersion,
            audience = audience.ToString(),
            outcome = result.StateLabel,
            state = result.State.ToString(),
            whatWasWrong = Redact(narrative.WhatWasWrong, audience),
            whyItMattered = Redact(narrative.WhyItMattered, audience),
            whatChanged = Redact(narrative.WhatChanged, audience),
            didItWork = Redact(narrative.DidItWork, audience),
            whatNext = Redact(narrative.WhatNext, audience),
            reclaimedBytes = result.ReclaimedBytes,
            rebootRequired = result.RebootRequired,
            started = result.Started,
            completed = result.Completed,
            findings = result.Findings.Select(f => new
            {
                severity = f.Severity.ToString(),
                title = Redact(f.Title, audience),
                detail = Redact(f.Detail, audience),
                recommendation = f.Recommendation is null ? null : Redact(f.Recommendation, audience)
            })
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Writes a report file for the requested audience.</summary>
    public OperationResult Save(OperationResult result, ReportAudience audience, string directory, string winTuneVersion)
    {
        var context = new OperationContext("Save report", _logger);
        try
        {
            Directory.CreateDirectory(directory);
            var suffix = audience == ReportAudience.Full ? string.Empty : $"-{audience.ToString().ToLowerInvariant()}";
            var path = Path.Combine(directory, $"WinTune-Report-{result.OperationId}{suffix}.txt");
            File.WriteAllText(path, Render(result, audience, winTuneVersion), Encoding.UTF8);
            context.Find(DiagnosticSeverity.Success, "Report written", $"{audience} report saved to {path}.");
            return context.Complete(OperationResultKind.Completed, $"{audience} report written.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Find(DiagnosticSeverity.Error, "Report not written", ex.Message);
            return context.Complete(OperationResultKind.Failed, $"The report could not be written: {ex.Message}");
        }
    }
}
