using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>One WinTune task registered with Windows Task Scheduler.</summary>
public sealed record ScheduledTaskInfo(
    string TaskName,
    string Profile,
    string Schedule,
    bool Enabled,
    string? LastRunTime,
    string? LastTaskResult,
    string? NextRunTime);

/// <summary>
/// Registers WinTune profiles as Windows scheduled tasks.
/// </summary>
/// <remarks>
/// Scheduling is delegated to <c>schtasks.exe</c> rather than reimplemented, so a task behaves like any other
/// Windows scheduled task: it shows up in Task Scheduler, survives reboots, and an administrator can manage it
/// with the same tools they already use. The task simply launches <c>WinTune.exe --profile &lt;name&gt; --quiet</c>.
/// <para>
/// Task names are namespaced and validated, and every argument reaching <c>schtasks.exe</c> is quoted, so a
/// profile name can never inject additional scheduler switches. Registration is refused without a Pro license:
/// unattended execution is exactly the capability being sold, and gating it is the whole point.
/// </para>
/// </remarks>
public sealed class ScheduleService
{
    internal const string TaskPrefix = "WinTune - ";
    private const int MaxTaskNameLength = 200;

    private readonly IProcessExecutor _processes;
    private readonly ProLicensingService _license;
    private readonly JsonlLogger _logger;

    public ScheduleService(IProcessExecutor processes, ProLicensingService license, JsonlLogger logger)
    {
        _processes = processes;
        _license = license;
        _logger = logger;
    }

    /// <summary>The absolute path of the executable Task Scheduler will launch.</summary>
    internal static string ExecutablePath => Environment.ProcessPath ?? "WinTune.exe";

    /// <summary>Schedules that a user may ask for, mapped to the <c>schtasks</c> switch that implements them.</summary>
    internal static readonly (string Name, string Switch)[] SupportedSchedules =
    [
        ("Daily", "/SC DAILY"),
        ("Weekly", "/SC WEEKLY /D SUN"),
        ("Hourly", "/SC HOURLY"),
        ("On startup", "/SC ONSTART"),
        ("On logon", "/SC ONLOGON")
    ];

    /// <summary>
    /// Builds the <c>schtasks.exe</c> command line for a profile. Separated from the call so the quoting and
    /// argument validation can be asserted by tests without touching the machine's task store.
    /// </summary>
    internal static string BuildCreateCommand(string profile, string scheduleName, string? taskNameOverride = null)
    {
        var taskName = ValidateTaskName(taskNameOverride ?? $"{TaskPrefix}{profile} {scheduleName}");
        var schedule = SupportedSchedules.FirstOrDefault(s => string.Equals(s.Name, scheduleName, StringComparison.OrdinalIgnoreCase));
        if (schedule.Name is null)
            throw new ArgumentException(
                $"'{scheduleName}' is not a supported schedule. Choose one of: {string.Join(", ", SupportedSchedules.Select(s => s.Name))}.",
                nameof(scheduleName));
        if (string.IsNullOrWhiteSpace(profile))
            throw new ArgumentException("A profile name is required.", nameof(profile));

        var executable = Quote(ExecutablePath);
        var arguments = Quote($"--profile {QuoteForRunAs(profile)} --quiet");
        return $"/Create /TN {Quote(taskName)} /TR {Quote($"{executable} {arguments}")} {schedule.Switch} /F";
    }

    /// <summary>
    /// Task names are namespaced and restricted. Windows would accept almost anything here, so the characters
    /// that make a name ambiguous in Task Scheduler or awkward in a log are refused instead of quoted around.
    /// </summary>
    internal static string ValidateTaskName(string taskName)
    {
        if (string.IsNullOrWhiteSpace(taskName)) throw new ArgumentException("A task name is required.", nameof(taskName));
        if (taskName.Length > MaxTaskNameLength) throw new ArgumentException($"The task name is longer than {MaxTaskNameLength} characters.", nameof(taskName));
        if (!taskName.StartsWith(TaskPrefix, StringComparison.Ordinal))
            throw new ArgumentException($"The task name must start with '{TaskPrefix}' so WinTune only manages its own tasks.", nameof(taskName));
        foreach (var c in taskName)
        {
            // Stricter than Windows requires on purpose. A task name is built from a profile name, and anything
            // needing quoting or escaping is a caller bug rather than something a user would type, so it is
            // refused here instead of being escaped into a command line where it would mean something else.
            if (c is '\\' or '/' or '"' or ':' or '*' or '?' or '<' or '>' or '|' or '&' or ';' or '^' or '%'
                or '(' or ')' or '!' or '$' or '`' or '\'' or '\r' or '\n')
                throw new ArgumentException($"The task name contains '{c}', which is not allowed.", nameof(taskName));
        }
        return taskName;
    }

    public async Task<OperationResult> ScheduleAsync(string profile, string scheduleName, string? taskNameOverride = null, CancellationToken ct = default)
    {
        if (!_license.IsUnlocked(ProTier.Pro, out var gateMessage))
            return Gated("Schedule maintenance", gateMessage);

        string command;
        string taskName;
        try
        {
            command = BuildCreateCommand(profile, scheduleName, taskNameOverride);
            taskName = ValidateTaskName(taskNameOverride ?? $"{TaskPrefix}{profile} {scheduleName}");
        }
        catch (ArgumentException ex)
        {
            return Failed("Schedule maintenance", ex.Message);
        }

        try
        {
            var result = await _processes.RunAsync("schtasks.exe", command, runAsAdmin: false, ct, TimeSpan.FromSeconds(60));
            if (!result.Success)
            {
                var detail = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput.Trim() : result.StandardError.Trim();
                return Failed("Schedule maintenance", $"Task Scheduler rejected the task: {detail}");
            }

            _logger.Info("Scheduled task created", new { taskName, profile, schedule = scheduleName });
            var ctx = new OperationContext("Schedule maintenance", _logger);
            ctx.Find(DiagnosticSeverity.Success, "Task registered",
                $"'{taskName}' will run '{ExecutablePath}' --profile {profile} --quiet on the {scheduleName} schedule.",
                "Open Task Scheduler to edit or disable it.");
            return ctx.Complete(OperationResultKind.Completed, $"Scheduled '{taskName}' ({scheduleName}).");
        }
        catch (TimeoutException ex)
        {
            return Failed("Schedule maintenance", $"Task Scheduler did not respond in time: {ex.Message}");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _logger.Error("Scheduled task creation failed", ex, new { taskName });
            return Failed("Schedule maintenance", $"The task could not be created: {ex.Message}");
        }
    }

    public async Task<OperationResult> RemoveAsync(string taskName, CancellationToken ct = default)
    {
        if (!_license.IsUnlocked(ProTier.Pro, out var gateMessage))
            return Gated("Remove scheduled task", gateMessage);

        string name;
        try
        {
            name = ValidateTaskName(taskName);
        }
        catch (ArgumentException ex)
        {
            return Failed("Remove scheduled task", ex.Message);
        }

        try
        {
            var result = await _processes.RunAsync("schtasks.exe", $"/Delete /TN {Quote(name)} /F", false, ct, TimeSpan.FromSeconds(60));
            if (!result.Success)
                return Failed("Remove scheduled task", $"Task Scheduler could not delete '{name}': {result.StandardError.Trim()}");

            _logger.Info("Scheduled task removed", new { taskName = name });
            var ctx = new OperationContext("Remove scheduled task", _logger);
            ctx.Find(DiagnosticSeverity.Success, "Task removed", $"'{name}' is no longer scheduled.");
            return ctx.Complete(OperationResultKind.Completed, $"Removed '{name}'.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or TimeoutException)
        {
            return Failed("Remove scheduled task", $"The task could not be removed: {ex.Message}");
        }
    }

    /// <summary>Lists WinTune's own scheduled tasks. Non-WinTune tasks are never touched or shown as removable.</summary>
    public async Task<OperationResult> ListAsync(CancellationToken ct = default)
    {
        if (!_license.IsUnlocked(ProTier.Pro, out var gateMessage))
            return Gated("List scheduled tasks", gateMessage);

        var ctx = new OperationContext("List scheduled tasks", _logger);
        try
        {
            var result = await _processes.RunAsync(
                "schtasks.exe",
                "/Query /FO CSV /NH",
                false,
                ct,
                TimeSpan.FromSeconds(60));

            var tasks = new List<ScheduledTaskInfo>();
            if (result.Success)
            {
                foreach (var row in ParseTaskCsv(result.StandardOutput))
                {
                    if (!row.TaskName.StartsWith(TaskPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    tasks.Add(row);
                }
            }
            else
            {
                ctx.Log(DiagnosticSeverity.Warning, $"Task Scheduler query returned: {result.StandardError.Trim()}");
            }

            foreach (var task in tasks)
                ctx.Find(DiagnosticSeverity.Info, task.TaskName, $"{task.Schedule} — {task.Profile}", $"Last result: {task.LastTaskResult ?? "unknown"}. Next run: {task.NextRunTime ?? "not scheduled"}.");

            var summary = tasks.Count == 0
                ? "No WinTune scheduled tasks are registered."
                : $"{tasks.Count} WinTune scheduled task(s) registered.";
            return ctx.Complete(OperationResultKind.Information, summary);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or TimeoutException)
        {
            return Failed("List scheduled tasks", $"Task Scheduler could not be queried: {ex.Message}");
        }
    }

    /// <summary>
    /// Parses <c>schtasks /FO CSV</c> output. Returns only rows for WinTune tasks; header and unparseable rows
    /// are skipped rather than guessed at, so a locale or format change shows as "no tasks" instead of nonsense.
    /// </summary>
    internal static IReadOnlyList<ScheduledTaskInfo> ParseTaskCsv(string csv)
    {
        var tasks = new List<ScheduledTaskInfo>();
        if (string.IsNullOrWhiteSpace(csv)) return tasks;
        foreach (var line in csv.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith('"') && line.IndexOf("\",\"", StringComparison.Ordinal) < 0) continue;
            var fields = SplitCsvLine(line);
            if (fields.Count < 2) continue;
            var taskName = fields[0];
            if (string.IsNullOrWhiteSpace(taskName) || taskName.Equals("TaskName", StringComparison.OrdinalIgnoreCase)) continue;
            if (!taskName.StartsWith(TaskPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            var schedule = fields.Count > 2 ? fields[2] : "";
            var nextRun = fields.Count > 6 ? fields[6] : null;
            var status = fields.Count > 3 ? fields[3] : "";
            var lastResult = fields.Count > 5 ? fields[5] : null;
            tasks.Add(new ScheduledTaskInfo(taskName, schedule, schedule, !status.Equals("Disabled", StringComparison.OrdinalIgnoreCase), null, lastResult, nextRun));
        }
        return tasks;
    }

    internal static List<string> SplitCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                else inQuotes = !inQuotes;
            }
            else if (c == ',' && !inQuotes)
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else current.Append(c);
        }
        fields.Add(current.ToString());
        return fields;
    }

    /// <summary>
    /// Quotes a profile name for the scheduler's action string. The name has already been validated against the
    /// catalog by the runbook layer, so this only has to survive one level of Windows quoting.
    /// </summary>
    internal static string QuoteForRunAs(string value) => value.Contains(' ', StringComparison.Ordinal) ? $"\"{value}\"" : value;

    internal static string Quote(string value) => $"\"{value}\"";

    private OperationResult Gated(string name, string message)
    {
        var ctx = new OperationContext(name, _logger);
        ctx.Find(DiagnosticSeverity.Warning, "License required", message, "Scheduled maintenance is a Pro feature.");
        return ctx.Complete(OperationResultKind.UserActionRequired, message);
    }

    private OperationResult Failed(string name, string message)
    {
        var ctx = new OperationContext(name, _logger);
        ctx.Find(DiagnosticSeverity.Error, "Scheduling failed", message);
        return ctx.Complete(OperationResultKind.Failed, message);
    }
}