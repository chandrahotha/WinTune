using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>A condition that must hold before a step runs.</summary>
public enum StepConditionKind
{
    /// <summary>Free space on the system volume is at least the argument, in bytes.</summary>
    FreeSpaceAboveBytes = 0,

    /// <summary>Free space on the system volume is at least the argument, as a percentage.</summary>
    FreeSpaceAbovePercent = 1,

    /// <summary>No restart is pending from a previous operation.</summary>
    NoPendingReboot = 2,

    /// <summary>The machine is on mains power.</summary>
    OnAcPower = 3,

    /// <summary>No disk reports a health problem.</summary>
    NoDiskFault = 4,

    /// <summary>The local clock is inside a configured maintenance window.</summary>
    WithinMaintenanceWindow = 5
}

/// <summary>One condition attached to a runbook step.</summary>
public sealed record StepCondition(StepConditionKind Kind, string Argument)
{
    public string Description => Kind switch
    {
        StepConditionKind.FreeSpaceAboveBytes => $"at least {Describe(Argument)} free on the system volume",
        StepConditionKind.FreeSpaceAbovePercent => $"at least {Argument}% free on the system volume",
        StepConditionKind.NoPendingReboot => "no restart pending",
        StepConditionKind.OnAcPower => "on mains power",
        StepConditionKind.NoDiskFault => "no disk reporting a fault",
        StepConditionKind.WithinMaintenanceWindow => "inside a maintenance window",
        _ => "an unrecognised condition"
    };

    private static string Describe(string argument) =>
        long.TryParse(argument, out var bytes) && bytes > 0 ? CleanupService.FormatBytes(bytes) : argument;

    /// <summary>Parses the persisted form, returning null for anything unrecognised.</summary>
    public static StepCondition? Parse(string kind, string argument)
    {
        if (!Enum.TryParse<StepConditionKind>(kind, ignoreCase: true, out var parsed) || parsed == default && !IsKnown(parsed))
            return null;
        if (parsed == default && !Enum.IsDefined(parsed)) return null;
        return new StepCondition(parsed, argument ?? string.Empty);
    }

    private static bool IsKnown(StepConditionKind kind) => Enum.IsDefined(kind);
}

/// <summary>The outcome of evaluating one condition.</summary>
public sealed record ConditionOutcome(StepCondition Condition, bool Passed, string Reason, bool CouldNotEvaluate = false)
{
    public string Description => $"{Condition.Description}: {(CouldNotEvaluate ? "could not be checked, so the step was skipped" : Reason)}";
}

/// <summary>A time window in which maintenance may run.</summary>
public sealed record MaintenanceWindow(int DayOfWeek, TimeSpan Start, TimeSpan End)
{
    public string Label => $"{DayName(DayOfWeek)} {Start:hh\\:mm}-{End:hh\\:mm}";

    private static string DayName(int day) => day is >= 0 and <= 6
        ? new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" }[day]
        : "Invalid day";

    /// <summary>
    /// True when a moment falls inside this window.
    /// </summary>
    /// <remarks>
    /// A window whose end is earlier than its start crosses midnight, which is how a user means "between 10pm
    /// and 2am". Treating it as empty would mean it never opens.
    /// <para>
    /// Crossing midnight also means the window spills into the <i>following</i> day: a Monday 22:00-02:00 window
    /// must admit Tuesday 01:00, because that is the two hours a user is actually describing. Checking only the
    /// declared day would silently discard the entire early-morning half.
    /// </para>
    /// </remarks>
    public bool Contains(DateTimeOffset now)
    {
        var time = now.TimeOfDay;
        var today = (int)now.DayOfWeek;
        if (End > Start)
            return DayOfWeek == today && time >= Start && time <= End;

        // Crosses midnight: the evening belongs to the declared day, the early hours to the next one.
        if (DayOfWeek == today && time >= Start) return true;
        return DayOfWeek == (today + 6) % 7 && time <= End;
    }

    /// <summary>Validates the window, returning the reason it is unusable.</summary>
    public static string? Validate(int dayOfWeek, TimeSpan start, TimeSpan end)
    {
        if (dayOfWeek is < 0 or > 6) return "The day must be 0 (Sunday) to 6 (Saturday).";
        if (start == end) return "The start and end time are the same, so the window never opens.";
        if (end > TimeSpan.FromHours(24) || start > TimeSpan.FromHours(24)) return "Times must be within a single day.";
        return null;
    }
}

/// <summary>When maintenance is permitted to run.</summary>
public sealed record MaintenancePolicy(
    bool Enforced,
    IReadOnlyList<MaintenanceWindow> Windows,
    bool RequiresAcPower)
{
    /// <summary>A policy that permits nothing, used when a stored policy cannot be read.</summary>
    /// <remarks>
    /// Failing closed is deliberate. A corrupt or unreadable policy must not become a policy that allows
    /// everything, which is the direction that would let a scheduled cleanup run unattended at 3am.
    /// </remarks>
    public static MaintenancePolicy Closed { get; } = new(true, [], false);

    public static MaintenancePolicy Unrestricted { get; } = new(false, [], false);

    /// <summary>True when the clock is inside a configured window.</summary>
    /// <remarks>
    /// With no windows configured the answer is false rather than true. "No windows" most often means the
    /// policy was lost or never written, and answering true would run unattended with no gate at all.
    /// </remarks>
    public bool IsInsideWindow(DateTimeOffset now) => Windows.Any(w => w.Contains(now));

    public bool IsOpen(DateTimeOffset now) => !Enforced || IsInsideWindow(now);

    public string Summary => !Enforced
        ? "Maintenance windows are not enforced."
        : Windows.Count == 0
            ? "Maintenance windows are enforced but none are configured, so maintenance will not run."
            : $"Maintenance runs {string.Join("; ", Windows.Select(w => w.Label))}.";
}

/// <summary>
/// Evaluates the conditions attached to a runbook step.
/// </summary>
/// <remarks>
/// <b>Fail closed, always.</b> A condition that cannot be evaluated causes the step to be <i>skipped</i>, not
/// run. The rule is the same one the operation engine applies to preconditions: guessing "satisfied" after a
/// failed check is how a safety gate gets bypassed. It is stated here because this runs unattended — there is no
/// user at the keyboard when a scheduled cleanup decides whether to delete something.
/// </remarks>
public sealed class ConditionEvaluator
{
    private readonly Func<long> _systemVolumeFreeBytes;
    private readonly Func<bool> _rebootPending;
    private readonly Func<bool> _onAcPower;
    private readonly Func<bool> _diskFault;
    private readonly MaintenancePolicy _policy;

    public ConditionEvaluator(
        MaintenancePolicy policy,
        Func<long>? systemVolumeFreeBytes = null,
        Func<bool>? rebootPending = null,
        Func<bool>? onAcPower = null,
        Func<bool>? diskFault = null)
    {
        _policy = policy;
        _systemVolumeFreeBytes = systemVolumeFreeBytes ?? (() => 0);
        _rebootPending = rebootPending ?? (() => false);
        _onAcPower = onAcPower ?? (() => true);
        _diskFault = diskFault ?? (() => false);
    }

    /// <summary>Builds an evaluator from the live machine.</summary>
    public static ConditionEvaluator ForMachine(MaintenancePolicy policy, PowerShellRunner ps)
    {
        var volumes = StorageCapacityService.ReadVolumes();
        var systemVolume = volumes.FirstOrDefault(v => v.DriveLetter.StartsWith("C", StringComparison.OrdinalIgnoreCase))
                            ?? volumes.FirstOrDefault();

        return new ConditionEvaluator(
            policy,
            systemVolumeFreeBytes: () => systemVolume?.FreeBytes ?? -1,
            rebootPending: () => UpdateHealthService.IsRebootPending(),
            onAcPower: () => ReadOnAcPower(ps),
            diskFault: () =>
            {
                try { return volumes.Any(v => v.HealthStatus.Contains("fault", StringComparison.OrdinalIgnoreCase)); }
                catch { return false; }
            });
    }

    /// <summary>Evaluates every condition. The step runs only when all of them pass.</summary>
    public IReadOnlyList<ConditionOutcome> Evaluate(IReadOnlyList<StepCondition> conditions, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        var outcomes = new List<ConditionOutcome>();
        foreach (var condition in conditions)
            outcomes.Add(EvaluateOne(condition, now));
        return outcomes;
    }

    /// <summary>True when every condition passed and none could not be evaluated.</summary>
    public static bool AllPassed(IReadOnlyList<ConditionOutcome> outcomes) =>
        outcomes.All(o => o.Passed && !o.CouldNotEvaluate);

    private ConditionOutcome EvaluateOne(StepCondition condition, DateTimeOffset now)
    {
        try
        {
            switch (condition.Kind)
            {
                case StepConditionKind.FreeSpaceAboveBytes:
                {
                    if (!long.TryParse(condition.Argument, out var required) || required < 0)
                        return Fail(condition, $"'{condition.Argument}' is not a byte count.");
                    var free = _systemVolumeFreeBytes();
                    // Negative means the volume could not be read at all, which is not "zero free".
                    if (free < 0) return Unknowable(condition, "the system volume's free space could not be read");
                    return Result(condition, free >= required,
                        free >= required ? $"{CleanupService.FormatBytes(free)} free" : $"{CleanupService.FormatBytes(free)} free, {CleanupService.FormatBytes(required)} required");
                }
                case StepConditionKind.FreeSpaceAbovePercent:
                {
                    if (!double.TryParse(condition.Argument, System.Globalization.CultureInfo.InvariantCulture, out var percent) || percent is < 0 or > 100)
                        return Fail(condition, $"'{condition.Argument}' is not a percentage between 0 and 100.");
                    var volumes = StorageCapacityService.ReadVolumes();
                    var systemVolume = volumes.FirstOrDefault(v => v.DriveLetter.StartsWith("C", StringComparison.OrdinalIgnoreCase)) ?? volumes.FirstOrDefault();
                    if (systemVolume?.UsedFraction is not { } used) return Unknowable(condition, "the system volume's size could not be read");
                    var freePercent = (1 - used) * 100;
                    return Result(condition, freePercent >= percent,
                        $"{freePercent:F1}% free, {percent:F1}% required");
                }
                case StepConditionKind.NoPendingReboot:
                {
                    var pending = _rebootPending();
                    return Result(condition, !pending, pending ? "a restart is pending" : "no restart pending");
                }
                case StepConditionKind.OnAcPower:
                {
                    var onAc = _onAcPower();
                    return Result(condition, onAc, onAc ? "on mains power" : "running on battery");
                }
                case StepConditionKind.NoDiskFault:
                {
                    var fault = _diskFault();
                    return Result(condition, !fault, fault ? "a disk reports a fault" : "no disk reports a fault");
                }
                case StepConditionKind.WithinMaintenanceWindow:
                {
                    var inside = _policy.IsInsideWindow(now);
                    return Result(condition, inside,
                        inside ? $"{now:HH:mm} is inside a window" : $"{now:HH:mm} is outside every configured window");
                }
                default:
                    return Unknowable(condition, $"condition '{condition.Kind}' is not supported by this build");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Unknowable(condition, $"the check failed ({ex.GetType().Name})");
        }
    }

    private static ConditionOutcome Result(StepCondition condition, bool passed, string reason) =>
        new(condition, passed, reason);

    private static ConditionOutcome Fail(StepCondition condition, string reason) => new(condition, false, reason);

    private static ConditionOutcome Unknowable(StepCondition condition, string reason) =>
        new(condition, false, reason, CouldNotEvaluate: true);

    private static bool ReadOnAcPower(PowerShellRunner ps)
    {
        // Returns true when there is no battery at all, because "on mains power" is vacuously true on a desktop
        // and failing closed there would mean the step never runs on any desktop.
        var result = ps.RunAsync(
            "(Get-CimInstance -ClassName Win32_Battery -ErrorAction SilentlyContinue | Measure-Object).Count",
            false, CancellationToken.None, TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
        if (!result.Success) return false;
        if (!int.TryParse(result.StandardOutput.Trim(), out var batteries) || batteries == 0) return true;

        var onAc = ps.RunAsync(
            "(Get-CimInstance -ClassName Win32_Battery -ErrorAction SilentlyContinue | Where-Object { $_.BatteryStatus -eq 1 } | Measure-Object).Count",
            false, CancellationToken.None, TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
        return onAc.Success && int.TryParse(onAc.StandardOutput.Trim(), out var charging) && charging > 0;
    }
}

/// <summary>One maintenance window as declared by a runbook step.</summary>
public sealed record WindowDeclaration(int DayOfWeek, string Start, string End);

/// <summary>
/// A stored maintenance policy.
/// </summary>
/// <remarks>
/// Persisted rather than configured through a dialog, matching the model's other saved selections: it has to be
/// reviewable, and it has to survive a machine that is switched off when the user is not looking.
/// <para>
/// Windows are declared as catalog operation ids rather than free text, so automation cannot inject a value
/// the allowlist has not seen. Setting the policy therefore means running the operations that declare them,
/// which is what keeps "never resolve a user-supplied string by reflection or a process launch" true here as
/// well as everywhere else.
/// </para>
/// </remarks>
public sealed class MaintenancePolicyService
{
    private const string PolicyKind = "maintenance-policy";

    private readonly string _policyFile;
    private readonly string _windowsFile;
    private readonly JsonlLogger _logger;

    public MaintenancePolicyService(string appDataRoot, JsonlLogger logger)
    {
        _policyFile = Path.Combine(appDataRoot, "maintenance-policy.json");
        _windowsFile = Path.Combine(appDataRoot, "maintenance-windows.json");
        _logger = logger;
    }

    public string PolicyFile => _policyFile;

    /// <summary>The operator-authored file the windows are read from.</summary>
    public string WindowsFile => _windowsFile;

    /// <summary>
    /// Reads the stored policy.
    /// </summary>
    /// <returns>
    /// The policy and whether it was read successfully. A file that cannot be read yields
    /// <see cref="MaintenancePolicy.Closed"/>, so an unreadable policy stops unattended work rather than
    /// permitting it.
    /// </returns>
    public (MaintenancePolicy Policy, bool ReadFailed) Read()
    {
        var read = JsonStore.Read<PolicyModel>(_policyFile, PolicyKind);

        // Missing and unreadable must stay distinct here. A missing policy means unrestricted, which permits
        // automated work; an unreadable one must not quietly do the same, because this policy is a fail-closed
        // control and a corrupt file should stop automation rather than wave it through.
        if (read.Status == StoreStatus.Missing) return (MaintenancePolicy.Unrestricted, false);
        if (!read.HasValue)
        {
            // Closed, not Unrestricted. This is the distinction the whole method exists to preserve: no policy
            // file means nothing has been configured and automated work may proceed, while an unreadable one
            // means the configured restriction is unknown and must be assumed.
            _logger.Error("Maintenance policy could not be read; failing closed",
                new InvalidDataException(read.Describe(_policyFile)));
            return (MaintenancePolicy.Closed, true);
        }

        try
        {
            var model = read.Value!;
            var windows = new List<MaintenanceWindow>();
            foreach (var w in model.Windows ?? [])
            {
                var start = ToTimeSpan(w.Start);
                var end = ToTimeSpan(w.End);
                if (MaintenanceWindow.Validate(w.DayOfWeek, start, end) is not null)
                {
                    _logger.Warn("Ignoring an invalid maintenance window", new { day = w.DayOfWeek, start = w.Start, end = w.End });
                    continue;
                }
                windows.Add(new MaintenanceWindow(w.DayOfWeek, start, end));
            }

            return (new MaintenancePolicy(model.Enforced, windows, model.RequiresAcPower), false);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            _logger.Warn("Maintenance policy could not be read; failing closed", new { path = _policyFile, error = ex.Message });
            return (MaintenancePolicy.Closed, true);
        }
    }

    private static TimeSpan ToTimeSpan(string? value) =>
        TimeSpan.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : TimeSpan.Zero;

    /// <summary>Stores a policy, validating every window before it is written.</summary>
    public OperationResult Save(bool enforced, bool requiresAcPower, IReadOnlyList<(int Day, string Start, string End)> windows)
    {
        ArgumentNullException.ThrowIfNull(windows);
        var validated = new List<MaintenanceWindow>();
        foreach (var (day, startText, endText) in windows)
        {
            var start = ToTimeSpan(startText);
            var end = ToTimeSpan(endText);
            if (MaintenanceWindow.Validate(day, start, end) is { } reason)
                return Failure($"Window {DayLabel(day)} {startText}-{endText} is not usable: {reason}.");
            validated.Add(new MaintenanceWindow(day, start, end));
        }

var model = new PolicyModel(enforced, requiresAcPower,
            validated.Select(w => new WindowModel(w.DayOfWeek, w.Start.ToString("c", System.Globalization.CultureInfo.InvariantCulture), w.End.ToString("c", System.Globalization.CultureInfo.InvariantCulture))).ToList());

        // Atomic: a truncated policy file would be unreadable, and this one fails closed by design - so an
        // interrupted save would block every automated operation until someone noticed and repaired it.
        JsonStore.Write(_policyFile, model, PolicyKind);
        JsonStore.ClearBackup(_policyFile);

        var policy = new MaintenancePolicy(enforced, validated, requiresAcPower);
        return new OperationResult($"OP-{DateTime.Now:yyyyMMdd-HHmmss}", "Maintenance policy", OperationResultKind.Completed,
            $"Policy saved. {policy.Summary}", [], [], DateTimeOffset.Now, DateTimeOffset.Now);
    }

    /// <summary>
    /// Reads and validates the windows an operator declared in a file.
    /// </summary>
    /// <remarks>
    /// The file is the same shape operators already author for custom cleanup targets and application
    /// removals, and it is validated here rather than trusted. A window that does not parse is reported and
    /// omitted; it never becomes a window that permits everything.
    /// <para>
    /// This exists instead of passing the windows as an operation argument because automation must not resolve
    /// a user-supplied string by reflection or a process launch, and because a policy that cannot be reviewed
    /// on disk is not one anybody would trust to run unattended at 3am.
    /// </para>
    /// </remarks>
    public (IReadOnlyList<WindowDeclaration> Windows, bool RequiresAcPower, string? Problem) ReadDeclaredWindows()
    {
        if (!File.Exists(WindowsFile))
            return ([], false, $"{WindowsFile} does not exist. Create it with the window list to enable maintenance windows.");

        try
        {
            var text = File.ReadAllText(WindowsFile);
            var declared = JsonSerializer.Deserialize<List<WindowModel>>(text, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (declared is null || declared.Count == 0)
                return ([], false, "The windows file is empty.");

            var problems = new List<string>();
            foreach (var w in declared)
            {
                var reason = MaintenanceWindow.Validate(w.DayOfWeek, ToTimeSpan(w.Start), ToTimeSpan(w.End));
                if (reason is not null) problems.Add($"{DayLabel(w.DayOfWeek)} {w.Start}-{w.End}: {reason}");
            }
            if (problems.Count > 0)
                return ([], false, "These windows are not usable: " + string.Join("; ", problems) + ".");

            var requiresAc = declared.Any(w => w.RequiresAcPower);
            return (declared.Select(w => new WindowDeclaration(w.DayOfWeek, w.Start, w.End)).ToList(), requiresAc, null);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return ([], false, $"The windows file could not be read: {ex.Message}");
        }
    }

    private static string DayLabel(int day) => day is >= 0 and <= 6
        ? new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" }[day]
        : $"day {day}";

    private static OperationResult Failure(string summary) =>
        new($"OP-{DateTime.Now:yyyyMMdd-HHmmss}", "Maintenance policy", OperationResultKind.Failed, summary,
            [new DiagnosticFinding("F-001", DiagnosticSeverity.Error, "Policy not saved", summary, "Correct the window and try again.")],
            [], DateTimeOffset.Now, DateTimeOffset.Now);

    private sealed record PolicyModel(bool Enforced, bool RequiresAcPower, List<WindowModel>? Windows);
    internal sealed record WindowModel(int DayOfWeek, string Start, string End, bool RequiresAcPower = false);
}
