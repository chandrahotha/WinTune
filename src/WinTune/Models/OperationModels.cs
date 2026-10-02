namespace WinTune.Models;

public enum OperationRisk { Safe, Review, Dangerous }
public enum OperationResultKind { Fixed, Completed, UserActionRequired, Information, Failed }
public enum DiagnosticSeverity { Info, Success, Warning, Error }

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
