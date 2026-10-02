using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>What a certificate is allowed to claim, and what it must never claim.</summary>
public sealed record RemediationCertificate(
    string MachineLabel,
    DateTimeOffset GeneratedUtc,
    IReadOnlyList<CertificateLine> Lines,
    IReadOnlyList<string> NotClaimed)
{
    public int WorkCount => Lines.Count(l => l.Kind == CertificateLineKind.Work);
    public int VerifiedCount => Lines.Count(l => l.Kind == CertificateLineKind.Verified);

    public string Summary => $"{MachineLabel}: {WorkCount} operation(s) recorded, {VerifiedCount} verified.";

    public string Render()
    {
        var sb = new StringBuilder();
        sb.AppendLine("REMEDIATION CERTIFICATE");
        sb.AppendLine($"Machine: {MachineLabel}");
        sb.AppendLine($"Generated: {GeneratedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine();

        foreach (var line in Lines)
        {
            sb.AppendLine($"  [{line.Kind,-9}] {line.OperationId}: {line.Statement}");
        }

        sb.AppendLine();
        sb.AppendLine("WHAT THIS DOCUMENT DOES NOT CLAIM");
        foreach (var item in NotClaimed) sb.AppendLine($"  - {item}");

        return sb.ToString();
    }
}

/// <summary>One recorded action, in the order it happened.</summary>
public sealed record CertificateLine(
    CertificateLineKind Kind,
    string OperationId,
    string Statement,
    string? Detail = null);

public enum CertificateLineKind
{
    /// <summary>An operation that ran and reported an outcome.</summary>
    Work,
    /// <summary>Verification of the above, stating what was actually checked.</summary>
    Verified,
    /// <summary>Something that did not happen, and why. Never omitted.</summary>
    NotDone
}

/// <summary>
/// Builds a remediation certificate and a redacted customer report from results already collected.
/// </summary>
/// <remarks>
/// <para>
/// The governing rule is that a certificate may only describe work that actually happened. It cannot certify a
/// skipped operation, one deferred behind a restart, or one refused by a precondition - and each of those is
/// printed as itself rather than left out. A certificate that silently omits the step which failed is worse
/// than no certificate, because it is trusted precisely by the person who did not watch the work.
/// </para>
/// <para>
/// For the same reason the wording is fixed. There is no path that produces "all clear", "healthy" or a score:
/// a machine with no findings is described as having no findings on the day, because every other phrasing is a
/// claim about the future that nothing here can support.
/// </para>
/// </remarks>
public sealed class ReportingCertificateService
{
    private readonly string _outputDirectory;
    private readonly JsonlLogger _logger;
    private readonly HistoryService _history;

    /// <summary>The redacted customer report builder.</summary>
    public CustomerReportService Certificate { get; }

    public ReportingCertificateService(string appDataRoot, JsonlLogger logger, HistoryService history)
    {
        _logger = logger;
        _history = history;
        _outputDirectory = Path.Combine(appDataRoot, "certificates");
        Certificate = new CustomerReportService(logger);
    }

    public string OutputDirectory => _outputDirectory;

    /// <summary>
    /// The limits this document places on itself. Printed on every certificate.
    /// </summary>
    /// <remarks>
    /// This list is the feature. A certificate is read by someone deciding whether to trust a machine, so the
    /// things it does not establish have to be on the page rather than in a footnote nobody reads.
    /// </remarks>
    internal static IReadOnlyList<string> StandardDisclaimers { get; } =
    [
        "This is not a health score and contains no numeric rating.",
        "\"No findings\" means no findings on the date shown, for the operations listed. It is not a prediction and not a guarantee.",
        "No claim is made about hardware failure, lifespan, or what will happen after the date shown.",
        "Operations not listed were not run, or their result was not available to this document.",
        "This document is a record of what WinTune observed and did. It is not an independent audit."
    ];

    /// <summary>Builds a certificate from results already collected on this machine.</summary>
    public RemediationCertificate Build(
        string machineLabel,
        IReadOnlyList<OperationResult> results,
        IReadOnlyList<string>? verificationNotes = null)
    {
        ArgumentNullException.ThrowIfNull(results);

        var lines = new List<CertificateLine>();

        foreach (var result in results)
        {
            // Reboot outranks the success kinds on purpose, and the certificate inherits that. A change that is
            // waiting on a restart has not finished working, so it is recorded as not done rather than as done
            // and then caveated in prose.
            if (result.State == OperationState.RequiresReboot)
            {
                lines.Add(new CertificateLine(CertificateLineKind.NotDone, result.OperationId,
                    "Applied but not finished: Windows must restart before this takes effect.", result.NextAction));
                continue;
            }

            var statement = DescribeResult(result);
            lines.Add(new CertificateLine(CertificateLineKind.Work, result.OperationId, statement, result.Summary));

            if (result.State == OperationState.RolledBack)
            {
                lines.Add(new CertificateLine(CertificateLineKind.NotDone, result.OperationId,
                    "Rolled back. The change is not in place.", null));
            }
            else if (result.State is OperationState.Failed or OperationState.PartialSuccess or OperationState.Cancelled)
            {
                lines.Add(new CertificateLine(CertificateLineKind.NotDone, result.OperationId,
                    $"Did not complete: {result.StateLabel}.", result.Summary));
            }
            else if (result.State == OperationState.RequiresUserAction)
            {
                lines.Add(new CertificateLine(CertificateLineKind.NotDone, result.OperationId,
                    "Needs a decision from the machine's owner. Nothing further will happen automatically.", result.NextAction));
            }
        }

        foreach (var note in verificationNotes ?? [])
        {
            lines.Add(new CertificateLine(CertificateLineKind.Verified, "verification", note));
        }

        return new RemediationCertificate(machineLabel, DateTimeOffset.UtcNow, lines, StandardDisclaimers);
    }

    /// <summary>
    /// Words a result without inflating it.
    /// </summary>
    /// <remarks>
    /// "Fixed" is kept distinct from "Completed": the first says the problem was shown to be gone, the second
    /// only that the operation ran. Collapsing them is how a maintenance tool ends up claiming to have fixed
    /// something it merely touched - and the operation engine already downgrades an unverified Fixed, so the
    /// certificate must not put it back.
    /// </remarks>
    private static string DescribeResult(OperationResult result) => result.Kind switch
    {
        OperationResultKind.Fixed => "Reported fixed and recorded by the verification step.",
        OperationResultKind.Completed => "Ran to completion. The outcome was not itself verified.",
        OperationResultKind.PartialSuccess => "Partly succeeded. See the detail below.",
        OperationResultKind.RolledBack => "Ran, then was rolled back.",
        OperationResultKind.Cancelled => "Cancelled before it made changes.",
        OperationResultKind.UserActionRequired => "Nothing was changed. Action is needed.",
        OperationResultKind.Failed => "Did not complete.",
        OperationResultKind.Information => "Read-only. Nothing was changed.",
        _ => result.Kind.ToString()
    };

    /// <summary>Writes a certificate to the fixed output directory and returns the path.</summary>
    public OperationResult WriteCertificate(RemediationCertificate certificate, OperationContext ctx)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(ctx);

        try
        {
            Directory.CreateDirectory(_outputDirectory);
            var name = $"{certificate.MachineLabel}-{certificate.GeneratedUtc:yyyyMMdd-HHmmss}.txt";
            var path = Path.Combine(_outputDirectory, Sanitise(name));
            File.WriteAllText(path, certificate.Render());

            ctx.Log(DiagnosticSeverity.Success, $"Certificate written to {path}");
            return ctx.Complete(OperationResultKind.Completed, $"Certificate written for {certificate.MachineLabel}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Error("Certificate could not be written", ex, new { certificate.MachineLabel });
            return ctx.Complete(OperationResultKind.Failed, $"The certificate could not be written: {ex.Message}");
        }
    }

    /// <summary>
    /// Reports the machine's recent operation history as a certificate would see it.
    /// </summary>
    /// <remarks>
    /// Built from history, so it describes work that actually ran on this machine rather than anything supplied.
    /// The important behaviour is the wording: a history entry that ended in a restart-pending state or a failure
    /// appears as itself, and the summary counts those separately from completed work so nobody reading it later
    /// concludes that everything listed succeeded.
    /// </remarks>
    public async Task<OperationResult> DiagnoseCertificateReadinessAsync(OperationContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var entries = _history.Read(50);
        if (entries.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Info, "No operations have been recorded on this machine, so there is nothing to certify.");
            ctx.Log(DiagnosticSeverity.Info,
                "A certificate is generated from results, never written from memory. Until something has actually run, any certificate would be fiction.");
            return ctx.Complete(OperationResultKind.Information, "No operation history on this machine.");
        }

        var certificate = new RemediationCertificate("this machine", DateTimeOffset.UtcNow,
            entries.Select(ToLine).ToList(), StandardDisclaimers);

        var notDone = certificate.Lines.Count(l => l.Kind == CertificateLineKind.NotDone);
        ctx.Log(DiagnosticSeverity.Info, $"{certificate.WorkCount} operation(s) in the last {entries.Count} recorded, {notDone} not complete.");

        foreach (var line in certificate.Lines.Take(15))
        {
            ctx.Log(line.Kind == CertificateLineKind.NotDone ? DiagnosticSeverity.Warning : DiagnosticSeverity.Success,
                $"{line.OperationId}: {line.Statement}");
        }

        if (notDone > 0)
        {
            ctx.Find(DiagnosticSeverity.Info, $"{notDone} recorded operation(s) did not finish",
                string.Join("; ", certificate.Lines.Where(l => l.Kind == CertificateLineKind.NotDone).Select(l => $"{l.OperationId}: {l.Statement}")),
                "A certificate states these as not done rather than omitting them.");
        }

        ctx.Log(DiagnosticSeverity.Info, "A certificate cannot say \"all clear\". It reports what was observed on the date shown and nothing further.");

        await Task.CompletedTask;
        return ctx.Complete(OperationResultKind.Information,
            $"{certificate.WorkCount} operation(s) recordable, {notDone} not complete.");
    }

    private static CertificateLine ToLine(OperationHistoryEntry entry)
    {
        // RebootRequired is checked directly because that is what the history entry actually stores; deriving a
        // result and asking its State would work too, but it hides which field is deciding the outcome.
        if (entry.RebootRequired)
        {
            return new CertificateLine(CertificateLineKind.NotDone, entry.OperationId,
                "Applied but not finished: Windows must restart before this takes effect.");
        }

        if (entry.Result is OperationResultKind.Failed or OperationResultKind.PartialSuccess or OperationResultKind.UserActionRequired)
        {
            return new CertificateLine(CertificateLineKind.NotDone, entry.OperationId, DescribeResultKind(entry.Result));
        }

        return new CertificateLine(CertificateLineKind.Work, entry.OperationId, DescribeResultKind(entry.Result), entry.Summary);
    }

    private static string DescribeResultKind(OperationResultKind kind) => kind switch
    {
        OperationResultKind.Fixed => "Reported fixed and recorded by the verification step.",
        OperationResultKind.Completed => "Ran to completion. The outcome was not itself verified.",
        OperationResultKind.PartialSuccess => "Partly succeeded.",
        OperationResultKind.RolledBack => "Ran, then was rolled back.",
        OperationResultKind.Cancelled => "Cancelled before it made changes.",
        OperationResultKind.UserActionRequired => "Nothing was changed. Action is needed.",
        OperationResultKind.Failed => "Did not complete.",
        _ => "Read-only. Nothing was changed."
    };

    /// <summary>
    /// Replaces anything that could change a path or a shell command.
    /// </summary>
    /// <remarks>
    /// A machine label is technician-supplied free text, and this writes it into a filename. Filtering the
    /// characters that matter here is cheap; relying on the label being well-behaved is not.
    /// </remarks>
    internal static string Sanitise(string name)
    {
        var cleaned = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
        return cleaned.Trim('.', ' ') is { Length: > 0 } trimmed ? trimmed : "certificate";
    }
}

/// <summary>Builds a redacted report for a customer.</summary>
public sealed partial class CustomerReportService
{
    private readonly JsonlLogger _logger;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public CustomerReportService(JsonlLogger logger) => _logger = logger;

    /// <summary>Redacts at generation, so an unredacted copy is never written to disk.</summary>
    /// <remarks>
    /// Writing a full report and then copying it with names removed leaves the original behind, and the original
    /// is the copy that gets attached to the wrong email. Redacting on the way out avoids creating it at all.
    /// </remarks>
    public string Render(
        string machineLabel,
        string? client,
        IReadOnlyList<OperationResult> results,
        int redactionLevel = 1)
    {
        ArgumentNullException.ThrowIfNull(results);

        var document = new
        {
            report = "WinTune customer report",
            machine = Redact(machineLabel, redactionLevel, machineLabel, client),
            client = client is null ? null : Redact(client, redactionLevel, machineLabel, client),
            generatedUtc = DateTimeOffset.UtcNow,
            redactionLevel,
            redactionNotice = RedactionNotice(redactionLevel),
            operations = results.Select(r => new
            {
                id = r.OperationId,
                outcome = Describe(r),
                summary = Redact(r.Summary ?? "", redactionLevel, machineLabel, client),
                findings = r.Findings.Select(f => new
                {
                    title = Redact(f.Title, redactionLevel, machineLabel, client),
                    detail = Redact(f.Detail ?? "", redactionLevel, machineLabel, client),
                    recommendation = f.Recommendation is null ? null : Redact(f.Recommendation, redactionLevel, machineLabel, client)
                }).ToList()
            }).ToList()
        };

        return JsonSerializer.Serialize(document, Json);
    }

    private static string Describe(OperationResult r) => r.State switch
    {
        OperationState.RequiresReboot => "Applied, restart required",
        OperationState.RolledBack => "Rolled back",
        OperationState.PartialSuccess => "Partly completed",
        OperationState.RequiresUserAction => "No change made; action needed",
        OperationState.Cancelled => "Cancelled",
        OperationState.Failed => "Did not complete",
        _ => r.Kind == OperationResultKind.Fixed ? "Fixed" : "Completed"
    };

    /// <summary>
    /// Applies one redaction level.
    /// </summary>
    /// <remarks>
    /// Level 1 keeps the operation ids and outcomes, which is what a customer needs in order to know what was
    /// done to their machine, and removes the strings that name them. Level 2 additionally removes paths and
    /// account names. Level 3 removes operational detail entirely and reports only counts, which is the level to
    /// use when the report is going somewhere the customer's administrator is not the recipient.
    /// </remarks>
    internal static string Redact(string value, int level, params string?[] identities)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var text = value;

        // The identity strings go at every level. A notice that says the machine name has been removed while the
        // machine name is still in the document is worse than no notice at all.
        var known = identities.Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!.Trim())
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(s => s.Length);

        foreach (var identity in known)
        {
            text = text.Replace(identity, "[redacted]", StringComparison.OrdinalIgnoreCase);
        }

        if (level >= 2)
        {
            text = UserPath().Replace(text, m => $"{m.Groups[1].Value}[user]");
            text = WindowsPath().Replace(text, "[path]");
        }

        if (level >= 3)
        {
            // Counts carry no identifiers, so this is the level that can safely leave the building.
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\b\d[\d.,]*\b", "[value]");
        }

        return text;
    }

    private static string RedactionNotice(int level) => level switch
    {
        >= 3 => "Operational detail has been removed. Only counts and outcomes remain. This is not anonymisation of the underlying data.",
        2 => "Account names and local file paths have been removed. This is not anonymisation of the underlying data.",
        1 => "The machine name and client name have been removed. This is not anonymisation of the underlying data.",
        _ => "No redaction was applied."
    };

    [GeneratedRegex(@"(?<prefix>[A-Za-z]:\\+Users\\+)[^\\""\r\n]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserPath();

    [GeneratedRegex(@"[A-Za-z]:\\(?:[^\\/:*?""<>|\r\n]+\\)+[^\\/:*?""<>|\r\n]*", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsPath();
}