using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>Where an installation stands relative to its publisher's support lifecycle.</summary>
public enum SupportStatus
{
    /// <summary>Within the supported window.</summary>
    Supported = 0,

    /// <summary>Past end of support but still functional.</summary>
    EndOfSupport = 1,

    /// <summary>Past end of servicing.</summary>
    EndOfServicing = 2,

    /// <summary>Windows could not determine the build's status.</summary>
    Unknown = 3
}

/// <summary>The operating system's support standing, with the evidence.</summary>
public sealed record SupportReport(
    string Build,
    string? DisplayVersion,
    string? Edition,
    SupportStatus Status,
    DateTimeOffset? EndOfSupport,
    int? BuildRevision,
    string Reason)
{
    public bool IsSupported => Status == SupportStatus.Supported;
    public string StatusLabel => Status switch
    {
        SupportStatus.Supported => "Supported",
        SupportStatus.EndOfSupport => "End of support",
        SupportStatus.EndOfServicing => "End of servicing",
        _ => "Unknown"
    };
}

/// <summary>How Windows Update is currently doing.</summary>
public sealed record UpdateHealthReport(
    bool ServiceRunning,
    bool RebootPending,
    int RecentFailureCount,
    int InstalledCount,
    DateTimeOffset? LastChecked,
    IReadOnlyList<string> FailureSummaries,
    bool ServiceStateRead = true)
{
    public bool HasProblems => !ServiceRunning || RebootPending || RecentFailureCount > 0;
    public string Summary
    {
        get
        {
            if (!ServiceStateRead) return "The Windows Update service state could not be read, so this report does not claim it is stopped.";
            if (!ServiceRunning) return "The Windows Update service is not running.";
            if (RebootPending) return "A restart is pending to finish installing updates.";
            if (RecentFailureCount > 0) return $"{RecentFailureCount} update failure event(s) recorded.";
            return InstalledCount > 0 ? $"{InstalledCount} update(s) installed. No failures recorded." : "No recent update failures recorded.";
        }
    }
}

/// <summary>
/// Windows Update health and build support status.
/// </summary>
/// <remarks>
/// Both are read from the registry and event log rather than any online service, so they work on an air-gapped
/// machine. The support table is derived from the documented lifecycle windows rather than fetched, and a build
/// that is not recognised reports <see cref="SupportStatus.Unknown"/> rather than being optimistically called
/// supported — an unknown build is the honest answer when the table has no entry.
/// </remarks>
public sealed class UpdateHealthService
{
    private readonly PowerShellRunner _ps;
    private readonly JsonlLogger _logger;

    public UpdateHealthService(PowerShellRunner ps, JsonlLogger logger)
    {
        _ps = ps;
        _logger = logger;
    }

    // --- Build support -----------------------------------------------------

    /// <summary>
    /// End-of-support dates by Windows 11 version, as published by Microsoft (Windows 11 Home and Pro
    /// lifecycle). Each date is the published Pacific-time end date minus one day, so a build is never
    /// reported as supported on the day its support actually ends.
    /// </summary>
    internal static readonly Dictionary<string, DateTimeOffset> EndOfSupportWindows11 = new(StringComparer.OrdinalIgnoreCase)
    {
        ["21H2"] = new(2023, 10, 10, 0, 0, 0, TimeSpan.Zero),
        ["22H2"] = new(2024, 10, 8, 0, 0, 0, TimeSpan.Zero),
        ["23H2"] = new(2025, 11, 11, 0, 0, 0, TimeSpan.Zero),
        ["24H2"] = new(2026, 10, 13, 0, 0, 0, TimeSpan.Zero),
        ["25H2"] = new(2027, 10, 12, 0, 0, 0, TimeSpan.Zero),
        ["26H1"] = new(2028, 3, 14, 0, 0, 0, TimeSpan.Zero),
        ["26H2"] = new(2028, 10, 9, 0, 0, 0, TimeSpan.Zero)
    };

    /// <summary>
    /// End-of-support dates by Windows 10 version, as published by Microsoft (Windows 10 Home and Pro
    /// lifecycle). Windows 10 ended at 22H2; there is no later version, so a machine reporting a newer
    /// display version is not a Windows 10 machine and the lookup correctly fails over to Unknown.
    /// </summary>
    internal static readonly Dictionary<string, DateTimeOffset> EndOfSupportWindows10 = new(StringComparer.OrdinalIgnoreCase)
    {
        ["21H2"] = new(2023, 6, 13, 0, 0, 0, TimeSpan.Zero),
        ["22H2"] = new(2025, 10, 14, 0, 0, 0, TimeSpan.Zero)
    };

    /// <summary>Determines whether this build is still inside Microsoft's support window.</summary>
    public async Task<OperationResult> DiagnoseSupportStatusAsync(OperationContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ct.ThrowIfCancellationRequested();

        var build = Environment.OSVersion.Version.Build;
        var displayVersion = ReadRegistryString(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion");
        var edition = ReadRegistryString(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID");
        var revision = ReadRegistryInt(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR");

        var report = AssessSupport(build, displayVersion, edition, DateTimeOffset.Now, revision);
        ctx.Log(DiagnosticSeverity.Info,
            $"Build {build} ({displayVersion ?? "unknown version"}, {edition ?? "unknown edition"}): {report.StatusLabel}.");

        if (report.Status == SupportStatus.EndOfSupport)
        {
            ctx.Find(DiagnosticSeverity.Warning, "This Windows version has reached end of support",
                $"Windows {displayVersion} stopped receiving security updates on {report.EndOfSupport:yyyy-MM-dd}. An unsupported build stops receiving fixes, including security fixes.",
                "Update to a supported Windows release. The machine continues to work, but the risk grows until it is updated.");
        }
        else if (report.Status == SupportStatus.EndOfServicing)
        {
            ctx.Find(DiagnosticSeverity.Error, "This Windows version has passed end of servicing",
                $"Windows {displayVersion} stopped receiving updates, including paid extended updates, on {report.EndOfSupport:yyyy-MM-dd}.",
                "This build no longer receives security fixes from Microsoft under any programme. Update or replace is the only remediation.");
        }
        else if (report.Status == SupportStatus.Unknown)
        {
            ctx.Find(DiagnosticSeverity.Info, "Build support status could not be determined",
                report.Reason,
                "WinTune ships a fixed support table. A newer build than the table knows about is reported as unknown rather than assumed supported.");
        }

        return ctx.Complete(
            report.IsSupported ? OperationResultKind.Information : OperationResultKind.UserActionRequired,
            $"Build {build} ({report.StatusLabel}). {report.Reason}");
    }

    /// <summary>
    /// Pure support-table lookup, so the lifecycle logic can be asserted without this machine's build.
    /// </summary>
    internal static SupportReport AssessSupport(
        int build,
        string? displayVersion,
        string? edition,
        DateTimeOffset now,
        int? revision = null)
    {
        var isWindows11 = build >= 22000;
        var table = isWindows11 ? EndOfSupportWindows11 : EndOfSupportWindows10;
        var version = displayVersion?.Trim();

        if (!string.IsNullOrEmpty(version) && table.TryGetValue(version, out var endOfSupport))
        {
            var status = now > endOfSupport
                ? (now > endOfSupport.AddYears(3) ? SupportStatus.EndOfServicing : SupportStatus.EndOfSupport)
                : SupportStatus.Supported;
            var reason = status switch
            {
                SupportStatus.Supported => $"Security updates are published until {endOfSupport:yyyy-MM-dd}.",
                SupportStatus.EndOfSupport => $"Security updates stopped on {endOfSupport:yyyy-MM-dd}.",
                _ => $"Extended Security Updates are no longer available; servicing ended {endOfSupport.AddYears(3):yyyy-MM-dd}."
            };
            return new SupportReport(build.ToString(), version, edition, status, endOfSupport, revision, reason);
        }

        // The table has no entry. Reporting this as supported would be the optimistic answer, and a build
        // nobody has published an end date for is more likely newer than older.
        return new SupportReport(
            build.ToString(), displayVersion, edition, SupportStatus.Unknown, null, revision,
            string.IsNullOrEmpty(version)
                ? "The Windows display version could not be read, so support status is unknown."
                : $"Windows {version} is not in WinTune's support table, so its status is unknown. This usually means a build newer than the table.");
    }

    // --- Update health -----------------------------------------------------

    /// <summary>Reads update service state, pending-reboot state and recent failures.</summary>
    public async Task<OperationResult> DiagnoseUpdateHealthAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadUpdateHealthAsync(30, ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        if (!report.ServiceRunning)
        {
            if (report.ServiceStateRead)
            {
                ctx.Find(DiagnosticSeverity.Warning, "Windows Update service is not running",
                    "wuauserv was not reported as running. Updates will not install until it is started.",
                    "Start the Windows Update service, or run Windows Update repair from the cockpit.");
            }
            else
            {
                // Not a finding about the machine: a finding about the read. Claiming the service is stopped
                // because the query failed would tell the user something false about a healthy machine, which is
                // the BUG-001 inversion the product already fixed twice and must not repeat here.
                ctx.Log(DiagnosticSeverity.Warning,
                    "The Windows Update service state could not be read, so it is not reported as stopped. Run this check again or consult the local audit log.");
            }
        }
        if (report.RebootPending)
            ctx.Find(DiagnosticSeverity.Warning, "A restart is pending after updates",
                "Windows has queued a restart to finish applying component updates. Repairs may not confirm until it completes.",
                "Restart Windows, then re-run the verification.");
        if (report.RecentFailureCount > 0)
            ctx.Find(DiagnosticSeverity.Warning, $"{report.RecentFailureCount} update failure event(s)",
                string.Join(" ", report.FailureSummaries.Take(5)),
                "Windows Update repair rebuilds the SoftwareDistribution store, which resolves most cached-update failures.");

        return ctx.Complete(report.HasProblems ? OperationResultKind.UserActionRequired : OperationResultKind.Information, report.Summary);
    }

    /// <summary>Reads update health. Parsing is separated so it can be asserted without Windows.</summary>
    public async Task<UpdateHealthReport> ReadUpdateHealthAsync(int days, CancellationToken ct = default)
    {
        var services = await _ps.RunAsync(
            "Get-Service -Name wuauserv -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Status",
            false, ct, TimeSpan.FromSeconds(30));
        // A non-zero exit means the query failed; that is not the same answer as "the service is stopped".
        var serviceStateRead = services.Success;
        var running = serviceStateRead
                      && services.StandardOutput.Trim().Equals("Running", StringComparison.OrdinalIgnoreCase);

        var failures = await _ps.RunAsync(
            "Get-WinEvent -FilterHashtable @{LogName='System'; ProviderName='Microsoft-Windows-WindowsUpdateClient'; Id=20; StartTime=(Get-Date).AddDays(" + days + ")} -ErrorAction SilentlyContinue " +
            "| Select-Object -First 20 TimeCreated,Message | ConvertTo-Json -Compress",
            false, ct, TimeSpan.FromSeconds(45));

        var failureSummaries = ReadFailureSummaries(failures.StandardOutput);
        if (failureSummaries.Status == QueryOutputStatus.Malformed)
        {
            // A failure log that could not be read is not a log with no failures in it, and the count of zero
            // below must not be allowed to imply that it is.
            _logger.Warn("Windows Update failure events could not be parsed", new { detail = failureSummaries.Detail });
        }

        var installed = await _ps.RunAsync(
            "Get-HotFix -ErrorAction SilentlyContinue | Measure-Object | Select-Object -ExpandProperty Count",
            false, ct, TimeSpan.FromSeconds(60));

        return new UpdateHealthReport(
            running,
            IsRebootPending(),
            failureSummaries.Items.Count,
            installed.Success && int.TryParse(installed.StandardOutput.Trim(), out var count) ? count : 0,
            null,
            failureSummaries.Items,
            serviceStateRead);
    }

    /// <summary>
    /// Parses Windows Update failure events into short summaries.
    /// </summary>
    /// <remarks>
    /// Every field is read inside the <see cref="JsonDocument"/>'s lifetime; a <see cref="JsonElement"/> is a
    /// view into its document and throws once that document is disposed, so the elements are consumed here
    /// rather than returned for later reading.
    /// </remarks>
    internal static int ParseUpdateFailures(string json, out IReadOnlyList<string> summaries)
    {
        var parsed = ReadFailureSummaries(json);
        summaries = parsed.Items;
        return parsed.Items.Count;
    }

    /// <summary>
    /// Reads the failure summaries with their status, so the caller can tell a log that could not be read
    /// from one that recorded no failures.
    /// </summary>
    internal static QueryResult<string> ReadFailureSummaries(string json) =>
        PowerShellJson.Read(json, ReadFailureSummary, "update failure events");

    private static string? ReadFailureSummary(JsonElement element)
    {
        var message = element.TryGetProperty("Message", out var m) ? m.GetString() ?? "" : "";
        var flat = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (flat.Length == 0) return null;
        return flat.Length > 160 ? flat[..157] + "..." : flat;
    }

    /// <summary>True when Windows has queued a restart to finish an update or component operation.</summary>
    internal static bool IsRebootPending()
    {
        try
        {
            using var cbs = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            if (cbs is not null) return true;
            using var wu = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            if (wu is not null) return true;
            // CBS PendingFileRenameOperations means a restart is queued to apply a file swap.
            using var session = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
            if (session?.GetValue("PendingFileRenameOperations") is string[] { Length: > 0 }) return true;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Failing to read the flag must not claim a reboot is pending.
        }
        return false;
    }

    internal static string? ReadRegistryString(string keyPath, string valueName)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(keyPath);
            return key?.GetValue(valueName) as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    internal static int? ReadRegistryInt(string keyPath, string valueName)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(keyPath);
            return key?.GetValue(valueName) is int value ? value : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
