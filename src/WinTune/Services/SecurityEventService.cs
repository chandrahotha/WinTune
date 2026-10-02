using System.Globalization;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>How current Defender's malware definitions are.</summary>
public sealed record SignatureAge(
    int? EngineVersion,
    int? SignatureAgeDays,
    DateTimeOffset? SignatureLastUpdated,
    string Status,
    int RealTimeProtectionEnabled)
{
    /// <summary>
    /// Days since the definitions were last updated, or null when Windows has not reported it.
    /// </summary>
    /// <remarks>
    /// Null is not zero. "No data" and "updated today" are different facts, and reporting the first as the
    /// second would tell the user their definitions are current when nothing is known.
    /// </remarks>
    public bool IsStale => SignatureAgeDays is { } days && days > 7;

    public bool IsUnknown => SignatureAgeDays is null;

    public string Summary => IsUnknown
        ? $"Definitions age is not available (status {Status})."
        : $"Definitions last updated {SignatureAgeDays} day(s) ago (status {Status}).";
}

/// <summary>One security-relevant event from the log.</summary>
public sealed record SecurityEvent(DateTimeOffset Timestamp, int EventId, string Provider, string Source, string Summary);

/// <summary>Security-relevant events, grouped by what they mean.</summary>
public sealed record SecurityEventReport(
    IReadOnlyList<SecurityEvent> Events,
    IReadOnlyList<(string Category, int Count, string Meaning)> Categories,
    int DaysExamined,
    bool Available = true)
{
    public string Summary => !Available
        ? "Security events could not be read."
        : Events.Count == 0
            ? $"No security-relevant events recorded in the last {DaysExamined} day(s)."
            : $"{Events.Count} security-relevant event(s) across {Categories.Count} category/categories.";
}

/// <summary>
/// Defender definition freshness and security-relevant event-log findings.
/// </summary>
/// <remarks>
/// Read-only. Two things that are easy to report badly.
/// <para>
/// <b>Signature age is not the same as protection state.</b> Defender can be switched on and still be running
/// on definitions from a month ago if a machine is offline much of the time. Those are two separate findings
/// with two separate causes, and this reports both.
/// </para>
/// <para>
/// <b>A category is not a verdict.</b> Logon failures are the most common security event on any machine and
/// usually mean a typo. What is reported is a count with the meaning of the category stated, and the
/// interpretation is left to the person who knows the machine. Nothing here calls anything an intrusion.
/// </para>
/// </remarks>
public sealed class SecurityEventService
{
    internal const int DefaultDays = 14;
    internal const int MaxEvents = 200;

    /// <summary>Definition age beyond which stale definitions are reported, in days.</summary>
    internal const int StaleSignatureDays = 7;

    private readonly PowerShellRunner _ps;
    private readonly JsonlLogger _logger;

    public SecurityEventService(PowerShellRunner ps, JsonlLogger logger)
    {
        _ps = ps;
        _logger = logger;
    }

    /// <summary>Reports how current Defender's definitions are.</summary>
    public async Task<OperationResult> DiagnoseSignatureAgeAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var age = await ReadSignatureAgeAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, age.Summary);

        ctx.Log(DiagnosticSeverity.Info,
            $"Real-time protection is {(age.RealTimeProtectionEnabled == 1 ? "on" : "off")}.");

        if (age.IsUnknown)
        {
            ctx.Find(DiagnosticSeverity.Info, "The age of the malware definitions could not be read",
                "Defender reported no signature age, which usually means the machine has not been online long enough to update, or that a third-party antivirus is providing real-time protection instead.",
                "Open Windows Security to confirm which product is providing protection. WinTune will not report freshness it could not read.");
            return ctx.Complete(OperationResultKind.Information, age.Summary);
        }

        if (age.IsStale)
        {
            ctx.Find(DiagnosticSeverity.Warning, $"Malware definitions are {age.SignatureAgeDays} day(s) old",
                $"The last signature update was on {age.SignatureLastUpdated?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}, with status '{age.Status}'. Protection is running against a definition set that old, so recently discovered threats are not detected.",
                "Connect to the internet and let Windows Security update. A machine that is offline much of the time needs a deliberate update schedule.");
        }

        return ctx.Complete(age.IsStale ? OperationResultKind.UserActionRequired : OperationResultKind.Information, age.Summary);
    }

    /// <summary>Reads Defender definition freshness.</summary>
    public async Task<SignatureAge> ReadSignatureAgeAsync(CancellationToken ct = default)
    {
        const string script = """
            Get-MpComputerStatus -ErrorAction SilentlyContinue |
              ForEach-Object {
                @(
                  [string]($_.AMEngineVersion)
                  [string]($_.AntivirusSignatureAge)
                  [string]($_.AntivirusSignatureLastUpdated)
                  [string]($_.AntivirusEnabled)
                  [string]($_.RealTimeProtectionEnabled)
                ) -join "`t"
              }
            """;
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(45));
        if (!result.Success)
        {
            _logger.Warn("Defender status query failed", new { error = result.StandardError });
            return new(null, null, null, "unknown", 0);
        }

        var row = PowerShellTable.ParseRows(result.StandardOutput).FirstOrDefault();
        if (row is null) return new(null, null, null, "unknown", 0);

        var engine = PowerShellTable.Decode(PowerShellTable.FieldAt(row, 0));
        // AntivirusSignatureAge is reported in days, but a machine that has never updated reports a very large
        // number rather than zero, and both are read here rather than inferred.
        var ageDays = PowerShellTable.DecodeInt(PowerShellTable.FieldAt(row, 1));
        var updated = PowerShellTable.Decode(PowerShellTable.FieldAt(row, 2));
        var enabled = PowerShellTable.Decode(PowerShellTable.FieldAt(row, 3));
        var realTime = PowerShellTable.DecodeInt(PowerShellTable.FieldAt(row, 4)) ?? 0;

        return new(
            int.TryParse(engine, out var e) ? e : null,
            ageDays,
            DateTimeOffset.TryParse(updated, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when) ? when : null,
            enabled is "True" or "1" ? "Enabled" : enabled is "False" or "0" ? "Disabled" : "unknown",
            realTime);
    }

    /// <summary>Reads security-relevant events and groups them by category.</summary>
    public async Task<OperationResult> DiagnoseSecurityEventsAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadSecurityEventsAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        if (!report.Available)
        {
            ctx.Log(DiagnosticSeverity.Info, "The security event channels could not be read on this machine.");
            return ctx.Complete(OperationResultKind.Information, report.Summary);
        }

        foreach (var (category, count, meaning) in report.Categories)
        {
            ctx.Find(DiagnosticSeverity.Info, $"{category}: {count} event(s) in the last {report.DaysExamined} day(s)",
                meaning,
                "This is a count and what the category means, not a verdict. Most of these are routine on any machine. Confirm against the accounts and times involved before concluding anything.");
        }

        return ctx.Complete(OperationResultKind.Information, report.Summary);
    }

    /// <summary>Reads the security and system logs.</summary>
    public async Task<SecurityEventReport> ReadSecurityEventsAsync(CancellationToken ct = default)
    {
        // $$ because the PowerShell hashtable literal @{ } collides with C# interpolation braces. With two dollars a
// hole is written {{name}} and a single brace is literal, which is what the PowerShell syntax needs.
        var script = $$"""
            $ids = @(4624, 4625, 4634, 4648, 4672, 4720, 4726, 4732, 4740, 4776, 1102, 4719)
            Get-WinEvent -FilterHashtable @{ LogName='Security'; Id=$ids; StartTime=(Get-Date).AddDays({{DefaultDays}}) } -ErrorAction SilentlyContinue |
              Select-Object -First {{MaxEvents}} TimeCreated,Id,ProviderName,Message |
              ConvertTo-Json -Compress
            """;
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(90));

        if (!result.Success)
        {
            // The Security log needs elevation to read. That is an expected condition, not a fault, and it is
            // reported as "could not read" rather than as "no security events".
            _logger.Warn("Security event query failed", new { error = result.StandardError });
            return new([], [], DefaultDays, Available: false);
        }
        if (string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            return new([], [], DefaultDays);
        }

        var events = ParseSecurityEvents(result.StandardOutput);
        return new(events, Categorise(events), DefaultDays);
    }

    internal static IReadOnlyList<SecurityEvent> ParseSecurityEvents(string? json)
    {
        var events = new List<SecurityEvent>();
        JsonRows.ForEachRow(json, element =>
        {
            var id = element.TryGetProperty("Id", out var i) && i.TryGetInt32(out var idValue) ? idValue : 0;
            if (id == 0) return;

            var message = JsonRows.Str(element, "Message").Replace('\r', ' ').Replace('\n', ' ').Trim();
            events.Add(new SecurityEvent(
                JsonRows.Str(element, "TimeCreated") is { Length: > 0 } raw && DateTimeOffset.TryParse(raw, out var when) ? when : DateTimeOffset.MinValue,
                id,
                JsonRows.Str(element, "ProviderName") is { Length: > 0 } provider ? provider : "Security",
                DescribeSource(message),
                message.Length > 200 ? message[..197] + "..." : message));
        });
        return events;
    }

    /// <summary>
    /// Pulls the account name out of a security event message.
    /// </summary>
    /// <remarks>
    /// The domain-qualified name is preserved rather than reduced to the leaf, because "jsmith" alone could
    /// refer to an account in several domains and the whole point of the finding is which one was involved. The
    /// token ends at whitespace, not at a backslash. Localised messages differ in wording, so this looks for the
    /// stable English token and returns an empty string when it cannot find one — a finding that names no
    /// account is more honest than one that names the wrong account.
    /// </remarks>
    internal static string DescribeSource(string message)
    {
        if (message.Length == 0) return string.Empty;
        foreach (var marker in new[] { "Account Name:", "Subject User Name:", "Target User Name:" })
        {
            var at = message.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            var rest = message[(at + marker.Length)..].TrimStart();
            var end = rest.IndexOfAny([' ', '\t', '\r', '\n']);
            var value = (end < 0 ? rest : rest[..end]).Trim().TrimEnd('.');
            if (value.Length > 0) return value;
        }
        return string.Empty;
    }

    /// <summary>Maps an event id to a category and what that category means.</summary>
    internal static string CategoryFor(int eventId) => eventId switch
    {
        4625 => "Failed logon",
        4624 => "Successful logon",
        4634 or 4648 => "Logoff or explicit credential use",
        4672 => "Special privileges assigned",
        4720 => "Account created",
        4726 => "Account deleted",
        4732 => "Added to a local group",
        4740 => "Added to a global group",
        4776 => "Credential validation",
        1102 => "Audit log cleared",
        4719 => "Audit policy changed",
        _ => "Other security event"
    };

    internal static IReadOnlyList<(string Category, int Count, string Meaning)> Categorise(IReadOnlyList<SecurityEvent> events) =>
        events.GroupBy(e => CategoryFor(e.EventId))
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (g.Key, g.Count(), MeaningFor(g.Key, g.Count())))
            .ToList();

    private static string MeaningFor(string category, int count) => category switch
    {
        "Failed logon" => $"{count} failed sign-in attempt(s). The most routine security event there is: a mistyped password produces one. Worth reviewing only if the attempts repeat against an account that was not mistyped.",
        "Successful logon" => $"{count} successful sign-in(s), including console, network and service logons.",
        "Audit log cleared" => "The audit log was cleared. This is normal on some managed systems and notable on others; it means whatever happened before that point is no longer in the log.",
        "Account created" => $"{count} account(s) were created.",
        "Account deleted" => $"{count} account(s) were deleted.",
        "Added to a local group" => $"{count} account(s) were added to a local group, including the Administrators group. This is how privilege escalation normally happens.",
        "Added to a global group" => $"{count} account(s) were added to a global group.",
        "Special privileges assigned" => $"{count} sign-in(s) were assigned special privileges, which is normal for an administrator account.",
        "Audit policy changed" => "The audit policy was changed, which alters what is recorded from now on.",
        "Credential validation" => $"{count} credential validation(s), usually a network sign-in using domain credentials.",
        _ => $"{count} event(s) in this category."
    };
}