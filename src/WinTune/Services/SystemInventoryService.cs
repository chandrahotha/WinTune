using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>One scheduled task, as Windows reports it.</summary>
public sealed record ScheduledTaskEntry(
    string TaskPath,
    string TaskName,
    string State,
    string? Author,
    string? Description,
    string? Triggers,
    DateTimeOffset? NextRun,
    DateTimeOffset? LastRun,
    int LastResult,
    string? LastRunOutcome)
{
    public string FullName => (TaskPath + TaskName).TrimStart('\\');
    public string Folder => TaskPath.Trim('\\').Replace('\\', '/');
    public bool IsEnabled => !State.Equals("Disabled", StringComparison.OrdinalIgnoreCase);
    public bool IsMicrosoftTask => TaskPath.StartsWith("\\Microsoft\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the last run ended in a failure.
    /// </summary>
    /// <remarks>
    /// 0x41301 (267011) is the code Task Scheduler uses for "the task was still running when it was last
    /// inspected". Reporting that as a failure sends the user chasing a long job that is working exactly as
    /// intended, so it is excluded explicitly rather than by guessing at the range.
    /// </remarks>
    public bool LastRunFailed => LastResult > 0 && LastResult != SystemInventoryService.TaskStillRunning;
}

/// <summary>One Windows service.</summary>
public sealed record ServiceEntry(
    string Name,
    string DisplayName,
    string Status,
    string StartType,
    string? Description)
{
    public bool IsRunning => Status.Equals("Running", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the service is configured to start at boot.
    /// </summary>
    /// <remarks>
    /// Win32_Service reports the start mode as "Auto"; Get-Service uses the longer "Automatic". Both are
    /// accepted so the classification does not depend on which cmdlet produced the row. Matching only
    /// "Automatic" would make every real automatic service look manual, and the "stopped but set to start
    /// automatically" finding would never fire on a real machine.
    /// </remarks>
    public bool IsAutomatic =>
        StartType.Equals("Auto", StringComparison.OrdinalIgnoreCase) ||
        StartType.Equals("Automatic", StringComparison.OrdinalIgnoreCase);

    public bool IsDisabled => StartType.Equals("Disabled", StringComparison.OrdinalIgnoreCase);
    public bool IsManual => StartType.Equals("Manual", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True for services that ship with Windows.
    /// </summary>
    /// <remarks>
    /// A hard-coded list rather than a guess. The distinction changes the advice: a Windows service that will
    /// not start is usually a broken component, while a third-party one that will not start is usually software
    /// the user chose to install and may legitimately want disabled at boot.
    /// </remarks>
    public bool IsWindowsService => WindowsServiceNames.Contains(Name);

    private static readonly HashSet<string> WindowsServiceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "RpcSs", "EventLog", "ProfSvc", "Themes", "AudioEndpointBuilder", "CryptSvc",
        "BITS", "wuauserv", "WinDefend", "Schedule", "Dnscache", "DcomLaunch", "RpcEptMapper",
        "W32Time", "Winmgmt", "Power", "PlugPlay", "UserManager", "SystemEventsBroker", "BrokerInfrastructure",
        "LicenseManager", "TrkWks", "LanmanServer", "LanmanWorkstation", "WinHttpAutoProxySvc",
        "NlaSvc", "netprofm", "Wcmsvc", "SysMain", "WSearch", "PcaSvc", "CDPUserSvc", "StateRepository"
    };
}

/// <summary>How many tasks failed, and who owns them.</summary>
public sealed record ScheduledTaskReport(
    IReadOnlyList<ScheduledTaskEntry> Tasks,
    IReadOnlyList<ScheduledTaskEntry> Failures,
    int EnabledCount,
    int DisabledCount,
    int MicrosoftCount,
    int ThirdPartyCount,
    bool QueryFailed = false)
{
    public bool HasFailures => Failures.Count > 0;

    /// <summary>
    /// What the inventory found.
    /// </summary>
    /// <remarks>
    /// A failed query is reported as a failure, never as an empty result. "No scheduled tasks" and "the query
    /// did not run" are opposite conclusions — the first means nothing is scheduled, the second means WinTune
    /// does not know — and a user who reads the wrong one draws the wrong conclusion about their machine.
    /// </remarks>
    public string Summary
    {
        get
        {
            if (QueryFailed) return "The scheduled task inventory could not be read, so nothing is known about scheduled tasks on this machine.";
            if (Tasks.Count == 0) return "No scheduled tasks were returned.";
            return $"{Tasks.Count} scheduled task(s): {EnabledCount} enabled, {DisabledCount} disabled. "
                 + (Failures.Count == 0
                     ? "None reported a failed last run."
                     : $"{Failures.Count} reported a failed last run.");
        }
    }
}

/// <summary>The service inventory, with the stopped-and-automatic set called out.</summary>
public sealed record ServiceReport(
    IReadOnlyList<ServiceEntry> Services,
    IReadOnlyList<ServiceEntry> StoppedAutomatic,
    IReadOnlyList<ServiceEntry> Disabled)
{
    public int RunningCount => Services.Count(s => s.IsRunning);

    public string Summary => Services.Count == 0
        ? "No services were returned."
        : $"{Services.Count} service(s): {RunningCount} running, {Services.Count - RunningCount} stopped. "
          + (StoppedAutomatic.Count == 0
              ? "None is set to start automatically while stopped."
              : $"{StoppedAutomatic.Count} set to start automatically but not running.");
}

/// <summary>
/// Scheduled task and service inventory.
/// </summary>
/// <remarks>
/// Read-only. Both inventories exist because "the machine is slow" is almost never diagnosable from a list of
/// things that are running — it is diagnosable from a task that has been failing every night and a service that
/// is set to start automatically and is not running. That second group is the useful one and is reported
/// separately, because a wall of stopped services on a Windows machine is normal and uninformative.
/// <para>
/// Nothing here disables anything. A failed task is evidence for the user to act on, and a task belongs to
/// software the user installed; WinTune has no basis for choosing which of those to break.
/// </para>
/// </remarks>
public sealed class SystemInventoryService
{
    /// <summary>Task Scheduler's code for "still running when last inspected".</summary>
    internal const int TaskStillRunning = 0x41301;

    internal const int MaxTasks = 300;
    internal const int MaxServices = 400;

    /// <summary>
    /// The scheduled task query.
    /// </summary>
    /// <remarks>
    /// Three things are deliberate. Each task is projected once and Get-ScheduledTaskInfo is called once per
    /// task, because projecting each run field as its own calculated property calls it three times per task and
    /// overruns any sensible timeout on a machine with a few hundred tasks. State is converted to a string
    /// because it is an enum. And every field is Base64-encoded rather than JSON-encoded, because Windows
    /// PowerShell 5.1 emits invalid JSON above a few tens of kilobytes — see <see cref="PowerShellTable"/> for
    /// why a scheduled task inventory is precisely that size.
    /// <para>
    /// The run times are assigned to variables rather than written inline. PowerShell 5.1 does not allow an
    /// <c>if</c> statement inside parentheses — only PowerShell 7 does — and a script written the PowerShell 7
    /// way fails on every Windows PowerShell install with "The term 'if' is not recognized".
    /// </para>
    /// <para>
    /// Fields are joined with a tab written as a PowerShell backtick-t, which is an ordinary character inside a
    /// C# raw string literal and needs no escaping here.
    /// </para>
    /// </remarks>
    private const string ScheduledTaskScript = """
        Get-ScheduledTask -ErrorAction SilentlyContinue |
          Select-Object -First LIMIT |
          ForEach-Object {
            $i = $_ | Get-ScheduledTaskInfo -ErrorAction SilentlyContinue
            $lastRun = if ($i.LastRunTime.Year -lt 1601) { '' } else { $i.LastRunTime.ToString('o') }
            $nextRun = if ($i.NextRunTime.Year -lt 1601) { '' } else { $i.NextRunTime.ToString('o') }
            $triggers = ($_.Triggers | ForEach-Object { $_.CimClass.CimClassName }) -join ','
            @(
              [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.TaskPath)))
              [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.TaskName)))
              [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.State.ToString())))
              [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.Author)))
              [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.Description)))
              [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($triggers)))
              [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($i.LastTaskResult)))
              [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($lastRun)))
              [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($nextRun)))
            ) -join "`t"
          }
        """;

    private const string ServiceScript = """
        Get-CimInstance Win32_Service -ErrorAction SilentlyContinue |
          Select-Object -First LIMIT |
          ForEach-Object {
            @(
              [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.Name)))
              [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.DisplayName)))
              [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.State)))
              [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.StartMode)))
              [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.Description)))
            ) -join "`t"
          }
        """;

    private readonly PowerShellRunner _ps;
    private readonly JsonlLogger _logger;

    public SystemInventoryService(PowerShellRunner ps, JsonlLogger logger)
    {
        _ps = ps;
        _logger = logger;
    }

    /// <summary>Lists scheduled tasks and highlights recent failures.</summary>
    public async Task<OperationResult> DiagnoseScheduledTasksAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadScheduledTasksAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        if (report.QueryFailed)
        {
            ctx.Find(DiagnosticSeverity.Error, "The scheduled task inventory could not be read",
                "The query against Task Scheduler did not complete, so WinTune cannot say anything about which tasks exist or whether any are failing.",
                "This is an environment problem rather than a finding about your machine. The command log under %LOCALAPPDATA%\\WinTune\\logs holds the underlying error.");
            return ctx.Complete(OperationResultKind.Failed, report.Summary);
        }

        if (!report.HasFailures)
        {
            ctx.Log(DiagnosticSeverity.Success, "No scheduled task reported a failed last run.");
            return ctx.Complete(OperationResultKind.Information, report.Summary);
        }

        foreach (var failure in report.Failures.Take(15))
        {
            var outcome = string.IsNullOrWhiteSpace(failure.LastRunOutcome)
                ? $"exit code 0x{failure.LastResult:X}"
                : failure.LastRunOutcome;
            var ran = failure.LastRun?.ToString("yyyy-MM-dd HH:mm") ?? "an unrecorded date";
            ctx.Find(DiagnosticSeverity.Warning, $"Failed: {failure.FullName}",
                $"The last run on {ran} ended with {outcome}. It is {(failure.IsEnabled ? "still enabled" : "disabled")} and set to run again.",
                failure.IsMicrosoftTask
                    ? "This is a Microsoft task. Check Windows Update and servicing history before disabling it."
                    : "This belongs to installed software. Identify the owning program before disabling it; WinTune does not disable tasks automatically.");
        }

        return ctx.Complete(OperationResultKind.UserActionRequired, report.Summary);
    }

    /// <summary>
    /// Reads the scheduled task inventory.
    /// </summary>
    /// <remarks>
    /// The script projects each task once and calls Get-ScheduledTaskInfo once per task. Projecting LastResult,
    /// LastRun and NextRun as three separate calculated properties calls it three times for every task, which on
    /// a machine with a few hundred tasks overruns any sensible timeout — and the failure mode is an
    /// authoritative-looking "no scheduled tasks" on a machine that has hundreds.
    /// <para>
    /// State is converted to a string because it is an enum and ConvertTo-Json emits its numeric value; a parser
    /// expecting text would read every task as having no state. Unset run times become null rather than
    /// 1/1/1601, which would otherwise render as a real run in the year 1601.
    /// </para>
    /// </remarks>
    public async Task<ScheduledTaskReport> ReadScheduledTasksAsync(CancellationToken ct = default)
    {
        var result = await _ps.RunAsync(
            ScheduledTaskScript.Replace("LIMIT", MaxTasks.ToString(), StringComparison.Ordinal),
            false, ct, TimeSpan.FromSeconds(120));

        if (!result.Success)
        {
            // Reported as a query failure, not as an empty machine. "No tasks" and "the query failed" lead to
            // opposite conclusions and must not look the same.
            _logger.Warn("Scheduled task query failed", new { error = result.StandardError });
            return new ScheduledTaskReport([], [], 0, 0, 0, 0, QueryFailed: true);
        }

        var tasks = ParseScheduledTasks(result.StandardOutput);
        var failures = tasks.Where(t => t.LastRunFailed).OrderByDescending(t => t.LastRun).ToList();
        return new ScheduledTaskReport(
            tasks, failures,
            tasks.Count(t => t.IsEnabled), tasks.Count(t => !t.IsEnabled),
            tasks.Count(t => t.IsMicrosoftTask), tasks.Count(t => !t.IsMicrosoftTask));
    }

    /// <summary>Lists services and highlights those set to automatic that are not running.</summary>
    public async Task<OperationResult> DiagnoseServicesAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadServicesAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        foreach (var service in report.StoppedAutomatic.Take(15))
        {
            ctx.Find(DiagnosticSeverity.Warning, $"Stopped but set to start automatically: {service.Name}",
                $"{service.DisplayName} is configured to start automatically but is not running. Anything that depends on it is failing for that reason, not by chance.",
                service.IsWindowsService
                    ? "This is a Windows service. Start it, or check the System event log for why it stopped."
                    : "This belongs to installed software. Start it, or set it to Manual if it is not needed at boot.");
        }

        return ctx.Complete(
            report.StoppedAutomatic.Count == 0 ? OperationResultKind.Information : OperationResultKind.UserActionRequired,
            report.Summary);
    }

    /// <summary>Reads the service inventory.</summary>
    public async Task<ServiceReport> ReadServicesAsync(CancellationToken ct = default)
    {
        var result = await _ps.RunAsync(
            ServiceScript.Replace("LIMIT", MaxServices.ToString(), StringComparison.Ordinal),
            false, ct, TimeSpan.FromSeconds(60));

        if (!result.Success)
        {
            _logger.Warn("Service inventory query failed", new { error = result.StandardError });
            return new ServiceReport([], [], []);
        }

        var services = ParseServices(result.StandardOutput);
        return new ServiceReport(
            services,
            services.Where(s => s.IsAutomatic && !s.IsRunning).OrderBy(s => s.Name, StringComparer.Ordinal).ToList(),
            services.Where(s => s.IsDisabled).OrderBy(s => s.Name, StringComparer.Ordinal).ToList());
    }

    // --- Parsing -----------------------------------------------------------

    /// <summary>Parses the scheduled task query. Exposed for assertion without a live Task Scheduler.</summary>
    /// <remarks>
    /// Reads the Base64 table format rather than JSON. See <see cref="PowerShellTable"/> — the JSON encoder in
    /// Windows PowerShell 5.1 produces malformed output at exactly this payload size, and a task description
    /// containing a quote is what triggers it.
    /// </remarks>
    internal static IReadOnlyList<ScheduledTaskEntry> ParseScheduledTasks(string? output)
    {
        var tasks = new List<ScheduledTaskEntry>();
        foreach (var row in PowerShellTable.ParseRows(output))
        {
            var name = PowerShellTable.Decode(PowerShellTable.FieldAt(row, 1)) ?? string.Empty;
            if (name.Length == 0) continue;
            tasks.Add(new ScheduledTaskEntry(
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 0)) ?? string.Empty,
                name,
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 2)) ?? string.Empty,
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 3)),
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 4)),
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 5)),
                ParseDate(PowerShellTable.Decode(PowerShellTable.FieldAt(row, 8))),
                ParseDate(PowerShellTable.Decode(PowerShellTable.FieldAt(row, 7))),
                PowerShellTable.DecodeInt(PowerShellTable.FieldAt(row, 6)) ?? 0,
                null));
        }
        return tasks;
    }

    /// <summary>Parses the service query.</summary>
    internal static IReadOnlyList<ServiceEntry> ParseServices(string? output)
    {
        var services = new List<ServiceEntry>();
        foreach (var row in PowerShellTable.ParseRows(output))
        {
            var name = PowerShellTable.Decode(PowerShellTable.FieldAt(row, 0)) ?? string.Empty;
            if (name.Length == 0) continue;
            services.Add(new ServiceEntry(
                name,
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 1)) ?? string.Empty,
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 2)) ?? string.Empty,
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 3)) ?? string.Empty,
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 4))));
        }
        return services;
    }

    /// <summary>
    /// Parses a run time, treating the blank field that means "never ran" as no date at all.
    /// </summary>
    private static DateTimeOffset? ParseDate(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : DateTimeOffset.TryParse(text, out var parsed) ? parsed : null;
}
