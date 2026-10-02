namespace WinTune.Models;

/// <summary>
/// The lifecycle state of an operation.
/// </summary>
/// <remarks>
/// The product never shows a bare "Operation failed". Every terminal state below carries a reason, what
/// changed, and whether a reboot or user action is needed, so the interface has something specific to say.
/// </remarks>
public enum OperationState
{
    Queued = 0,
    Precheck = 1,
    WaitingForUac = 2,
    Running = 3,
    Verifying = 4,
    Success = 5,
    PartialSuccess = 6,
    Failed = 7,
    RolledBack = 8,
    Cancelled = 9,
    RequiresReboot = 10,
    RequiresUserAction = 11
}

public enum DiagnosticSeverity { Info, Success, Warning, Error }

/// <summary>Terminal outcome of an operation.</summary>
public enum OperationResultKind
{
    Fixed = 0,
    Completed = 1,
    PartialSuccess = 2,
    UserActionRequired = 3,
    Information = 4,
    Failed = 5,
    Cancelled = 6,
    RolledBack = 7
}

public sealed record DiagnosticEvent(DateTimeOffset Timestamp, DiagnosticSeverity Severity, string Message);

public sealed record DiagnosticFinding(
    string Id,
    DiagnosticSeverity Severity,
    string Title,
    string Detail,
    string? Recommendation = null);

public sealed record OperationResult(
    string OperationId,
    string Name,
    OperationResultKind Kind,
    string Summary,
    IReadOnlyList<DiagnosticFinding> Findings,
    IReadOnlyList<DiagnosticEvent> Events,
    DateTimeOffset Started,
    DateTimeOffset Completed,
    bool RebootRequired = false,
    long? ReclaimedBytes = null)
{
    public TimeSpan Duration => Completed - Started;

    /// <summary>
    /// The specific lifecycle state this result represents.
    /// </summary>
    /// <remarks>
    /// Derived rather than stored, so an existing operation cannot end up reporting a state that contradicts
    /// its own result kind. This is what lets the interface say "needs a restart" or "cancelled" instead of
    /// collapsing everything into pass or fail.
    /// <para>
    /// The reboot check runs first, before the success kinds. A change that has been applied but needs a
    /// restart to take effect has not finished working yet, and reporting it as plain success is the specific
    /// dishonesty the verification model exists to prevent.
    /// </para>
    /// </remarks>
    public OperationState State => RebootRequired
        ? OperationState.RequiresReboot
        : Kind switch
        {
            OperationResultKind.Fixed => OperationState.Success,
            OperationResultKind.Completed => OperationState.Success,
            OperationResultKind.PartialSuccess => OperationState.PartialSuccess,
            OperationResultKind.UserActionRequired => OperationState.RequiresUserAction,
            OperationResultKind.Information => OperationState.Success,
            OperationResultKind.Cancelled => OperationState.Cancelled,
            OperationResultKind.RolledBack => OperationState.RolledBack,
            _ => OperationState.Failed
        };

    /// <summary>What the user has to do next, or an empty string when nothing is needed.</summary>
    public string NextAction => State switch
    {
        OperationState.RequiresReboot => "Restart Windows to finish applying the change, then re-run the verification step.",
        OperationState.RequiresUserAction => "Review the findings above and decide what to do; nothing further will happen automatically.",
        OperationState.PartialSuccess => "Part of this operation could not complete. The findings name what was skipped and why.",
        OperationState.Failed => "Nothing was changed beyond what the findings describe. Start with the read-only diagnosis for this area.",
        OperationState.Cancelled => "No further action needed. The operation was cancelled before it made changes.",
        _ => ""
    };

    public string StateLabel => State switch
    {
        OperationState.Success => "Completed",
        OperationState.PartialSuccess => "Partially completed",
        OperationState.RequiresReboot => "Restart required",
        OperationState.RequiresUserAction => "Action required",
        OperationState.RolledBack => "Rolled back",
        OperationState.Cancelled => "Cancelled",
        OperationState.Failed => "Failed",
        _ => State.ToString()
    };
}

public sealed record DiskSummary(
    string Name,
    string Root,
    long TotalBytes,
    long FreeBytes,
    string DriveType,
    string FileSystem,
    string MediaType = "Unknown")
{
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes <= 0 ? 0 : 100d * UsedBytes / TotalBytes;
}

public sealed record SystemSnapshot(
    string OsLabel,
    string Build,
    bool IsAdministrator,
    TimeSpan Uptime,
    IReadOnlyList<DiskSummary> Disks,
    long TotalMemoryBytes,
    long AvailableMemoryBytes,
    string MachineName,
    string UserName,
    string Architecture,
    string WindowsEdition,
    bool IsWindows)
{
    public double MemoryUsedPercent => TotalMemoryBytes <= 0 ? 0 : 100d * (TotalMemoryBytes - AvailableMemoryBytes) / TotalMemoryBytes;
}

public sealed record StorageItem(
    string Category,
    string Path,
    long SizeBytes,
    string Risk,
    string Action,
    string? Notes = null)
{
    public string FormattedSize => WinTune.Services.CleanupService.FormatBytes(SizeBytes);
}

public sealed record CleanupTarget(
    string Id,
    string Category,
    string Name,
    string Path,
    OperationRisk Risk,
    string Description,
    bool RequiresAdmin = false);

public sealed record CleanupEstimate(string TargetId, string Name, long CandidateBytes, OperationRisk Risk);

public sealed record StartupItem(
    string Name,
    string Command,
    string Location,
    string Publisher,
    string Impact,
    bool Enabled,
    bool CanDisable);

public sealed record ServiceStatusInfo(string Name, string DisplayName, string Status, string StartType, bool Critical);

public sealed record BatteryStatus(string Status, int Percent, bool IsPresent, bool IsCharging);

public sealed record OperationHistoryEntry(
    string OperationId,
    string Name,
    OperationResultKind Result,
    DateTimeOffset Started,
    DateTimeOffset Completed,
    bool RebootRequired,
    string Summary);

public sealed class LiveActivityEntry : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isExpanded;

    public DateTimeOffset Timestamp { get; }
    public DiagnosticSeverity Severity { get; }
    public string Stage { get; }
    public string Summary { get; }
    public string? Details { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded != value)
            {
                _isExpanded = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsExpanded)));
            }
        }
    }

    public bool HasDetails => !string.IsNullOrWhiteSpace(Details);

    public string SeverityLabel => Severity switch
    {
        DiagnosticSeverity.Success => "OK",
        DiagnosticSeverity.Warning => "WARN",
        DiagnosticSeverity.Error => "FAIL",
        _ => "INFO"
    };

    public string SeverityTone => Severity switch
    {
        DiagnosticSeverity.Success => "Good",
        DiagnosticSeverity.Warning => "Warning",
        DiagnosticSeverity.Error => "Bad",
        _ => "Neutral"
    };

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public LiveActivityEntry(DateTimeOffset timestamp, DiagnosticSeverity severity, string stage, string summary, string? details = null, bool isExpanded = false)
    {
        Timestamp = timestamp;
        Severity = severity;
        Stage = stage;
        Summary = summary;
        Details = details;
        _isExpanded = isExpanded;
    }
}
