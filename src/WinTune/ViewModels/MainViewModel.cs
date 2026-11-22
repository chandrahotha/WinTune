using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using WinTune.Theming;
using WinTune.UI;

namespace WinTune.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    /// <summary>Semantic tone keys consumed by XAML DataTriggers. Keep in sync with Styles.xaml.</summary>
    public static class ToneKeys
    {
        public const string Good = "Good";
        public const string Warning = "Warning";
        public const string Bad = "Bad";
        public const string Neutral = "Neutral";
    }

    private readonly ServiceContainer _services;
    private readonly IDialogService _dialogs;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private SystemSnapshot _snapshot;
    private string _operationStatus = "Ready";
    private string _lastResultLabel = "READY";
    private string _statusBandLabel = "Not assessed";
    private string _statusHeadline = "Run a diagnosis to see the evidence behind this status.";
    private string _systemDrive = "—";
    private string _systemFree = "—";
    private string _memory = "—";
    private string _admin = "NO";
    private string _findingSummary = "No diagnosis run yet.";
    private string _reclaimed = "—";
    private SystemStatusBand _statusBand = SystemStatusBand.Unknown;
    private bool _isBusy;
    private CancellationTokenSource? _operationCts;
    private readonly System.Collections.Concurrent.ConcurrentQueue<DiagnosticEvent> _pendingEvents = new();
    private int _dispatchScheduled;
    private System.Diagnostics.Stopwatch? _operationStopwatch;
    private System.Windows.Threading.DispatcherTimer? _durationTimer;
    private string _currentStage = "Ready";
    private string _operationDuration = "00:00";
    private string _selectedCategory = "ALL";
    private string _actionSearchText = string.Empty;
    private string _historySearchText = string.Empty;
    private int _historyLimit = 40;
    private const int MaxHistoryLimit = 200;
    private IReadOnlyList<ICommand>? _allCommands;

    private string _storageStatus = "Scanning…";
    private string _storageTone = ToneKeys.Good;
    private string _servicesStatus = "Monitoring key services";
    private string _servicesTone = ToneKeys.Good;
    // A subsystem is not "online" or "active" until something actually checked it. The cockpit used to assert
    // both before reading anything; these start neutral and only a diagnosis result changes them.
    private string _networkStatus = "Not checked yet";
    private string _networkTone = ToneKeys.Neutral;
    private string _securityStatus = "Defender & Firewall not checked";
    private string _securityTone = ToneKeys.Neutral;
    private string _powerStatus = "Power diagnostics ready";
    private string _powerTone = ToneKeys.Neutral;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<string> ConsoleLines { get; } = [];
    public ObservableCollection<LiveActivityEntry> LiveActivities { get; } = [];
    public ObservableCollection<ActionItem> MaintenanceActions { get; } = [];
    public ObservableCollection<ActionItem> FilteredActions { get; } = [];
    public ObservableCollection<OperationHistoryEntry> History { get; } = [];
    public ObservableCollection<OperationHistoryEntry> HistoryView { get; } = [];
    public ObservableCollection<StartupItem> StartupItems { get; } = [];
    public ObservableCollection<StorageItem> Findings { get; } = [];
    public ObservableCollection<DiagnosticFinding> OperationFindings { get; } = [];
    public ObservableCollection<string> AdvancedToolNames { get; } = [];

    public string OperationStatus { get => _operationStatus; private set => Set(ref _operationStatus, value); }
    public string LastResult { get => _lastResultLabel; private set { if (Set(ref _lastResultLabel, value)) Raise(nameof(LastResultTone)); } }
    // The status band, not a number. A single invented score weights three thresholds into one figure that
    // reads as precision the product does not have; the band plus the evidence behind it is both honest and
    // more useful. See SystemStatusService for the thresholds and why each one exists.
    public string StatusBandLabel { get => _statusBandLabel; private set => Set(ref _statusBandLabel, value); }
    public string StatusHeadline { get => _statusHeadline; private set => Set(ref _statusHeadline, value); }
    public SystemStatusBand StatusBand => _statusBand;
    public string StatusSummary { get; private set; } = "";
    public SystemStatusReport? StatusReport { get; private set; }
    public string SystemDrive { get => _systemDrive; private set => Set(ref _systemDrive, value); }
    public string SystemFree { get => _systemFree; private set => Set(ref _systemFree, value); }
    public string Memory { get => _memory; private set => Set(ref _memory, value); }
    public string AdminStatus { get => _admin; private set => Set(ref _admin, value); }
    public string FindingSummary { get => _findingSummary; private set => Set(ref _findingSummary, value); }
    public string Reclaimed { get => _reclaimed; private set => Set(ref _reclaimed, value); }
    public string CurrentStage { get => _currentStage; private set => Set(ref _currentStage, value); }
    public string OperationDuration { get => _operationDuration; private set => Set(ref _operationDuration, value); }
    public string SelectedCategory { get => _selectedCategory; set { if (Set(ref _selectedCategory, value)) UpdateFilteredActions(); } }
    public string ActionSearchText { get => _actionSearchText; set { if (Set(ref _actionSearchText, value)) UpdateFilteredActions(); } }
    public string HistorySearchText { get => _historySearchText; set { if (Set(ref _historySearchText, value)) ApplyHistoryFilter(); } }
    public string HistoryCountLabel => HistoryView.Count == 0
        ? "No matching runs"
        : _historySearchText.Trim().Length > 0
            ? $"{HistoryView.Count} of {History.Count} shown"
            : $"{HistoryView.Count} most recent run(s)";
    public bool HasHistoryView => HistoryView.Count > 0;
    public bool HasFilteredActions => FilteredActions.Count > 0;
    public bool CanShowMoreHistory => History.Count >= _historyLimit && _historyLimit < MaxHistoryLimit;
    public string ThemeLabel { get; private set; } = "DARK";

    public string StorageStatusSummary { get => _storageStatus; private set => Set(ref _storageStatus, value); }
    public string StorageTone { get => _storageTone; private set => Set(ref _storageTone, value); }
    public string ServicesStatusSummary { get => _servicesStatus; private set => Set(ref _servicesStatus, value); }
    public string ServicesTone { get => _servicesTone; private set => Set(ref _servicesTone, value); }
    public string NetworkStatusSummary { get => _networkStatus; private set => Set(ref _networkStatus, value); }
    public string NetworkTone { get => _networkTone; private set => Set(ref _networkTone, value); }
    public string SecurityStatusSummary { get => _securityStatus; private set => Set(ref _securityStatus, value); }
    public string SecurityTone { get => _securityTone; private set => Set(ref _securityTone, value); }
    public string PowerStatusSummary { get => _powerStatus; private set => Set(ref _powerStatus, value); }
    public string PowerTone { get => _powerTone; private set => Set(ref _powerTone, value); }

    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) { Raise(nameof(CanCancel)); RaiseEmptyStates(); } } }
    public bool CanStart => !IsBusy;
    public bool CanCancel => IsBusy;

    // Tone keys let XAML pick a semantic brush (DataTrigger) without a converter layer.
    public string LastResultTone => LastResult switch
    {
        "FIXED" => ToneKeys.Good,
        "COMPLETED" => ToneKeys.Good,
        "INFORMATION" => ToneKeys.Neutral,
        // A partial result is not a pass and not a failure: something was skipped and the user needs to know.
        "PARTIAL" => ToneKeys.Warning,
        "USER ACTION REQUIRED" => ToneKeys.Warning,
        "RUNNING" => ToneKeys.Neutral,
        "READY" => ToneKeys.Neutral,
        // Cancelling and rolling back are deliberate, safe outcomes, not errors.
        "CANCELLED" => ToneKeys.Neutral,
        "ROLLED BACK" => ToneKeys.Warning,
        _ => ToneKeys.Bad
    };
    public string StatusTone => _statusBand switch
    {
        SystemStatusBand.Healthy => ToneKeys.Good,
        SystemStatusBand.Attention => ToneKeys.Neutral,
        SystemStatusBand.Warning => ToneKeys.Warning,
        SystemStatusBand.Critical => ToneKeys.Bad,
        _ => ToneKeys.Neutral
    };

    // Empty-state flags so every list explains itself instead of rendering as a blank panel.
    public bool HasConsoleLines => ConsoleLines.Count > 0;
    public bool HasLiveActivities => LiveActivities.Count > 0;
    public bool HasOperationFindings => OperationFindings.Count > 0;
    public bool HasReviewItems => Findings.Count > 0;
    public bool HasStartupItems => StartupItems.Count > 0;
    public bool HasHistory => History.Count > 0;

    public string OsLabel => _snapshot.WindowsEdition.Length > 0 ? $"{_snapshot.WindowsEdition} • build {_snapshot.Build}" : $"Windows build {_snapshot.Build}";
    public string DeviceLabel => $"{_snapshot.MachineName} • {_snapshot.Architecture}";
    public string UptimeLabel => FormatUptime(_snapshot.Uptime);
    /// <summary>Single source of truth for the version string shown in the UI, read from the assembly.</summary>
    public string VersionLabel => ReportService.AppVersion;
    public string FooterVersion => $"WinTune {VersionLabel} by Digi Tracks";

    // --- Pro tier state -----------------------------------------------------
    // The Free tier is a complete product, so nothing here hides or disables a base operation. These properties
    // only describe which paid extras are unlocked, and are re-read after a license change.
    public string LicenseTierLabel { get; private set; } = "Checking…";
    public string LicenseDetail { get; private set; } = "";
    public string LicenseTone { get; private set; } = ToneKeys.Neutral;
    public bool IsProUnlocked => _isProUnlocked;
    public bool IsFreeTier => !IsProUnlocked;
    public string ProBadge => IsProUnlocked ? LicenseTierLabel.ToUpperInvariant() : "COMMUNITY";

    public ObservableCollection<ProFeatureEntry> ProFeatures { get; } = [];

    // --- Settings ----------------------------------------------------------
    // Three settings, each with a real reader in the product and a writer here. A setting that is stored
    // and never consulted looks like a preference while changing nothing, which is why the earlier
    // settings.json surface was deleted rather than left standing.
    public string SettingsThemeLabel { get => _settingsThemeLabel; private set => Set(ref _settingsThemeLabel, value); }
    public string ReportsDirectoryText { get => _reportsDirectoryText; set => Set(ref _reportsDirectoryText, value); }
    public bool PipeCaptureEnabled { get => _pipeCaptureEnabled; set => SetPipeCaptureSetting(value); }
    public string SettingsFileLabel { get; private set; } = "";
    public string SettingsStatus { get => _settingsStatus; private set => Set(ref _settingsStatus, value); }
    public string ReportsDirectorySummary { get => _reportsDirectorySummary; private set => Set(ref _reportsDirectorySummary, value); }

    public ICommand InstallLicenseCommand { get; }
    public ICommand RemoveLicenseCommand { get; }
    public ICommand RefreshLicenseCommand { get; }
    public ICommand ExportPdfCommand { get; }
    public ICommand SignReportCommand { get; }
    public ICommand ExportHistoryCsvCommand { get; }
    public ICommand ExportHistoryJsonCommand { get; }
    public ICommand BenchmarkCommand { get; }
    public ICommand RunSafeProfileCommand { get; }
    public ICommand ListSchedulesCommand { get; }
    public ICommand RegisterCustomTargetCommand { get; }
    public ICommand ChooseThemeCommand { get; }
    public ICommand ApplyReportsDirectoryCommand { get; }
    public ICommand ResetReportsDirectoryCommand { get; }

    private bool _isProUnlocked;
    private string _settingsThemeLabel = "";
    private string _reportsDirectoryText = "";
    private bool _pipeCaptureEnabled;
    private string _settingsStatus = "";
    private string _reportsDirectorySummary = "";
    private bool _auditFailureSurfaced;

    /// <summary>The most recent completed operation, so report-format actions have a real result to work from.</summary>
    private OperationResult? _lastCompletedResult;

    public IDialogService Dialogs => _dialogs;
    public ICommand SelectCategoryCommand { get; }
    public ICommand ShowMoreHistoryCommand { get; }
    public ICommand ToggleThemeCommand { get; }

    public ICommand RefreshCommand { get; }
    public ICommand FullCheckCommand { get; }
    public ICommand SafeMaintenanceCommand { get; }
    public ICommand CleanCommand { get; }
    public ICommand DeepCleanupCommand { get; }
    public ICommand RecycleBinCommand { get; }
    public ICommand BrowserCleanupCommand { get; }
    public ICommand DeveloperCleanupCommand { get; }
    public ICommand DockerCommand { get; }
    public ICommand PerformanceCommand { get; }
    public ICommand WindowsRepairCommand { get; }
    public ICommand WindowsUpdateCommand { get; }
    public ICommand NetworkRepairCommand { get; }
    public ICommand EscalateRepairCommand { get; }
    public ICommand OptimizeCommand { get; }
    public ICommand StorageCommand { get; }
    public ICommand LargeFilesCommand { get; }
    public ICommand DuplicatesCommand { get; }
    public ICommand DevicesCommand { get; }
    public ICommand AudioCommand { get; }
    public ICommand BluetoothCommand { get; }
    public ICommand PrinterCommand { get; }
    public ICommand StartupCommand { get; }
    public ICommand WindowsErrorsCommand { get; }
    public ICommand SecurityPostureCommand { get; }
    public ICommand ScheduledTasksCommand { get; }
    public ICommand ServiceInventoryCommand { get; }
    public ICommand StorageHealthCommand { get; }
    public ICommand NetworkConfigurationCommand { get; }
    public ICommand BatteryHistoryCommand { get; }
    public ICommand SleepConfigurationCommand { get; }
    public ICommand ThermalCommand { get; }
    public ICommand CrashHistoryCommand { get; }
    public ICommand HardwareErrorsCommand { get; }
    public ICommand UpdateHealthCommand { get; }
    public ICommand SupportStatusCommand { get; }
    public ICommand PowerCommand { get; }
    public ICommand BatteryReportCommand { get; }
    public ICommand OpenReportsCommand { get; }
    public ICommand OpenDataCommand { get; }
    public ICommand AboutCommand { get; }
    public ICommand CancelCommand { get; }

    public MainViewModel(ServiceContainer services, IDialogService? dialogs = null)
    {
        _services = services;
        _dialogs = dialogs ?? new WpfDialogService();
        _snapshot = services.SystemHealth.GetSnapshot();
        RefreshMetrics();
        TrackEmptyStates();

        // Route any command-level fault into the local log and into the visible findings. A command that
        // throws must not leave the cockpit showing READY as though nothing happened.
        void OnError(Exception ex)
        {
            services.Logger.Error("Command failed", ex);
            LastResult = "FAILED";
            OperationStatus = "A command failed. Review the findings and the local audit log.";
            OperationFindings.Insert(0, new DiagnosticFinding(
                "CMD-001", DiagnosticSeverity.Error, "A command failed",
                $"{ex.GetType().Name}: {ex.Message}",
                "Retry the action. If it fails again, the local log has the detailed context."));
            FindingSummary = $"Command failure • {ex.Message}";
        }

        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => CanStart, OnError);
        FullCheckCommand = new AsyncRelayCommand(FullCheckAsync, () => CanStart, OnError);
        SafeMaintenanceCommand = new AsyncRelayCommand(SafeMaintenanceAsync, () => CanStart, OnError);
        CleanCommand = new AsyncRelayCommand(CleanAsync, () => CanStart, OnError);
        DeepCleanupCommand = new AsyncRelayCommand(DeepCleanupAsync, () => CanStart, OnError);
        RecycleBinCommand = new AsyncRelayCommand(RecycleBinAsync, () => CanStart, OnError);
        BrowserCleanupCommand = new AsyncRelayCommand(BrowserCleanupAsync, () => CanStart, OnError);
        DeveloperCleanupCommand = new AsyncRelayCommand(DeveloperCleanupAsync, () => CanStart, OnError);
        DockerCommand = new AsyncRelayCommand(DockerAsync, () => CanStart, OnError);
        PerformanceCommand = new AsyncRelayCommand(PerformanceAsync, () => CanStart, OnError);
        WindowsRepairCommand = new AsyncRelayCommand(WindowsRepairAsync, () => CanStart, OnError);
        WindowsUpdateCommand = new AsyncRelayCommand(WindowsUpdateAsync, () => CanStart, OnError);
        NetworkRepairCommand = new AsyncRelayCommand(NetworkRepairAsync, () => CanStart, OnError);
        EscalateRepairCommand = new AsyncRelayCommand(EscalateRepairAsync, () => CanStart, OnError);
        OptimizeCommand = new AsyncRelayCommand(OptimizeAsync, () => CanStart, OnError);
        StorageCommand = new AsyncRelayCommand(StorageAsync, () => CanStart, OnError);
        LargeFilesCommand = new AsyncRelayCommand(LargeFilesAsync, () => CanStart, OnError);
        DuplicatesCommand = new AsyncRelayCommand(DuplicatesAsync, () => CanStart, OnError);
        DevicesCommand = new AsyncRelayCommand(DevicesAsync, () => CanStart, OnError);
        AudioCommand = new AsyncRelayCommand(AudioAsync, () => CanStart, OnError);
        BluetoothCommand = new AsyncRelayCommand(BluetoothAsync, () => CanStart, OnError);
        PrinterCommand = new AsyncRelayCommand(PrinterAsync, () => CanStart, OnError);
        StartupCommand = new AsyncRelayCommand(StartupAsync, () => CanStart, OnError);
        WindowsErrorsCommand = new AsyncRelayCommand(WindowsErrorsAsync, () => CanStart, OnError);
        ScheduledTasksCommand = new AsyncRelayCommand(ScheduledTasksAsync, () => CanStart, OnError);
        SecurityPostureCommand = new AsyncRelayCommand(SecurityPostureAsync, () => CanStart, OnError);
        ServiceInventoryCommand = new AsyncRelayCommand(ServiceInventoryAsync, () => CanStart, OnError);
        StorageHealthCommand = new AsyncRelayCommand(StorageHealthAsync, () => CanStart, OnError);
        NetworkConfigurationCommand = new AsyncRelayCommand(NetworkConfigurationAsync, () => CanStart, OnError);
        BatteryHistoryCommand = new AsyncRelayCommand(BatteryHistoryAsync, () => CanStart, OnError);
        SleepConfigurationCommand = new AsyncRelayCommand(SleepConfigurationAsync, () => CanStart, OnError);
        ThermalCommand = new AsyncRelayCommand(ThermalAsync, () => CanStart, OnError);
        CrashHistoryCommand = new AsyncRelayCommand(CrashHistoryAsync, () => CanStart, OnError);
        HardwareErrorsCommand = new AsyncRelayCommand(HardwareErrorsAsync, () => CanStart, OnError);
        UpdateHealthCommand = new AsyncRelayCommand(UpdateHealthAsync, () => CanStart, OnError);
        SupportStatusCommand = new AsyncRelayCommand(SupportStatusAsync, () => CanStart, OnError);
        PowerCommand = new AsyncRelayCommand(PowerAsync, () => CanStart, OnError);
        BatteryReportCommand = new AsyncRelayCommand(BatteryReportAsync, () => CanStart, OnError);
        OpenReportsCommand = new AsyncRelayCommand(OpenReportsAsync, () => CanStart, OnError);
        OpenDataCommand = new AsyncRelayCommand(OpenDataAsync, () => CanStart, OnError);
        AboutCommand = new AsyncRelayCommand(AboutAsync, () => CanStart, OnError);
        CancelCommand = new AsyncRelayCommand(CancelAsync, () => IsBusy, OnError);
        InstallLicenseCommand = new AsyncRelayCommand(InstallLicenseAsync, () => CanStart, OnError);
        RemoveLicenseCommand = new AsyncRelayCommand(RemoveLicenseAsync, () => CanStart, OnError);
        RefreshLicenseCommand = new AsyncRelayCommand(RefreshLicenseAsync, () => CanStart, OnError);
        ExportPdfCommand = new AsyncRelayCommand(ExportPdfAsync, () => CanStart, OnError);
        SignReportCommand = new AsyncRelayCommand(SignReportAsync, () => CanStart, OnError);
        ExportHistoryCsvCommand = new AsyncRelayCommand(ExportHistoryCsvAsync, () => CanStart, OnError);
        ExportHistoryJsonCommand = new AsyncRelayCommand(ExportHistoryJsonAsync, () => CanStart, OnError);
        BenchmarkCommand = new AsyncRelayCommand(BenchmarkAsync, () => CanStart, OnError);
        RunSafeProfileCommand = new AsyncRelayCommand(RunSafeProfileAsync, () => CanStart, OnError);
        ListSchedulesCommand = new AsyncRelayCommand(ListSchedulesAsync, () => CanStart, OnError);
        RegisterCustomTargetCommand = new AsyncRelayCommand(RegisterCustomTargetAsync, () => CanStart, OnError);
        ShowMoreHistoryCommand = new RelayCommand(ShowMoreHistory, () => CanShowMoreHistory);
        ToggleThemeCommand = new RelayCommand(ToggleTheme);
        ChooseThemeCommand = new RelayCommand(p => ChooseTheme(p?.ToString()), _ => CanStart);
        ApplyReportsDirectoryCommand = new RelayCommand(ApplyReportsDirectory, () => CanStart);
        ResetReportsDirectoryCommand = new RelayCommand(ResetReportsDirectory, () => CanStart);

        RefreshLicenseState();
        ThemeLabel = ThemeManager.Describe(ThemeManager.Current);
        RefreshSettingsSurface();
        SelectCategoryCommand = new RelayCommand(p => SelectedCategory = p?.ToString() ?? "ALL");

        MaintenanceActions.Add(new("FULL CHECK", "Diagnose the entire PC", FullCheckCommand, "◎", false, "Diagnostic"));
        MaintenanceActions.Add(new("SAFE MAINTENANCE", "Clean safe caches + review", SafeMaintenanceCommand, "✓", false, "Cleanup"));
        MaintenanceActions.Add(new("CLEAN PC", "Windows temporary cleanup", CleanCommand, "⌫", false, "Cleanup"));
        MaintenanceActions.Add(new("DEEP CLEAN", "Windows temp + component cleanup", DeepCleanupCommand, "✦", true, "Cleanup"));
        MaintenanceActions.Add(new("RECYCLE BIN", "Empty Recycle Bin", RecycleBinCommand, "⌁", false, "Cleanup"));
        MaintenanceActions.Add(new("BROWSER", "Clean browser caches", BrowserCleanupCommand, "◐", false, "Cleanup"));
        MaintenanceActions.Add(new("PC SLOW", "Find resource bottlenecks", PerformanceCommand, "↗", false, "Diagnostic"));
        MaintenanceActions.Add(new("STORAGE", "Analyze every fixed disk", StorageCommand, "▣", false, "Storage"));
        MaintenanceActions.Add(new("LARGE FILES", "Find files over 1 GB", LargeFilesCommand, "◈", false, "Storage"));
        MaintenanceActions.Add(new("DUPLICATES", "Find identical files", DuplicatesCommand, "◉", false, "Storage"));
        MaintenanceActions.Add(new("OPTIMIZE DRIVES", "Windows media-aware optimize", OptimizeCommand, "◫", true, "Storage"));
        MaintenanceActions.Add(new("FIX INTERNET", "Diagnose, then DNS/DHCP repair", NetworkRepairCommand, "⌁", true, "Repair"));
        // Escalation level 4. The product rules forbid presenting a network reset as an ordinary first-line
        // repair, so it is not a top-level action here. The command runs the escalation ladder: read-only
        // diagnosis, then the weak repair, and only a diagnosis that justifies it reaches the reset.
        MaintenanceActions.Add(new("ESCALATE REPAIR", "Diagnose, repair, then reset only if justified", EscalateRepairCommand, "⚠", true, "Repair"));
        MaintenanceActions.Add(new("REPAIR WINDOWS", "DISM + SFC component repair", WindowsRepairCommand, "⚙", true, "Repair"));
        MaintenanceActions.Add(new("WINDOWS UPDATE", "Repair update store/services", WindowsUpdateCommand, "⇩", true, "Repair"));
        MaintenanceActions.Add(new("DEVICES", "USB/audio/Bluetooth/device health", DevicesCommand, "◉", false, "Diagnostic"));
        MaintenanceActions.Add(new("AUDIO", "Restart Windows audio", AudioCommand, "♪", true, "Repair"));
        MaintenanceActions.Add(new("BLUETOOTH", "Restart Bluetooth service", BluetoothCommand, "◌", true, "Repair"));
        MaintenanceActions.Add(new("PRINTER", "Reset Print Spooler queue", PrinterCommand, "▤", true, "Repair"));
        MaintenanceActions.Add(new("STARTUP", "Review startup programs", StartupCommand, "◌", false, "System"));
        MaintenanceActions.Add(new("WINDOWS ERRORS", "Recent system errors", WindowsErrorsCommand, "!", false, "System"));
        MaintenanceActions.Add(new("DEVELOPER", "Developer cache analysis/cleanup", DeveloperCleanupCommand, "{}", false, "Cleanup"));
        MaintenanceActions.Add(new("DOCKER", "Docker storage + safe prune", DockerCommand, "▰", false, "Cleanup"));
        MaintenanceActions.Add(new("POWER", "Battery/power diagnostics", PowerCommand, "◒", false, "System"));
        MaintenanceActions.Add(new("BATTERY REPORT", "Generate Windows battery report", BatteryReportCommand, "▤", false, "System"));
        MaintenanceActions.Add(new("CRASH HISTORY", "Bug checks + application crashes", CrashHistoryCommand, "!", false, "System"));
        MaintenanceActions.Add(new("HARDWARE ERRORS", "WHEA hardware error history", HardwareErrorsCommand, "◆", false, "System"));
        MaintenanceActions.Add(new("UPDATE HEALTH", "Windows Update health", UpdateHealthCommand, "↻", false, "System"));
        MaintenanceActions.Add(new("SUPPORT STATUS", "Windows build support lifecycle", SupportStatusCommand, "◷", false, "System"));
        MaintenanceActions.Add(new("SECURITY POSTURE", "Defender, Firewall, BitLocker, Secure Boot, TPM, UAC", SecurityPostureCommand, "◆", false, "System"));
        MaintenanceActions.Add(new("SCHEDULED TASKS", "Task inventory + recent failures", ScheduledTasksCommand, "◷", false, "System"));
        MaintenanceActions.Add(new("SERVICES", "Service inventory", ServiceInventoryCommand, "◌", false, "System"));
        MaintenanceActions.Add(new("DISK HEALTH", "Disk health + storage footprint", StorageHealthCommand, "▤", false, "Storage"));
        MaintenanceActions.Add(new("NETWORK CONFIG", "Proxy + WinHTTP configuration", NetworkConfigurationCommand, "◌", false, "System"));
        MaintenanceActions.Add(new("BATTERY HISTORY", "Charge/discharge history + wear", BatteryHistoryCommand, "◒", false, "System"));
        MaintenanceActions.Add(new("SLEEP CONFIG", "Sleep/hibernate/Fast Startup", SleepConfigurationCommand, "◷", false, "System"));
        MaintenanceActions.Add(new("THERMAL", "CPU thermal readings", ThermalCommand, "◒", false, "System"));

        // Automation entry points. These live in the cockpit rather than only on the command line so a user can
        // discover unattended runs without reading the docs. A Pro feature is never disabled here: clicking it
        // explains what a license would unlock, which is not a nag screen.
        MaintenanceActions.Add(new("SAFE PROFILE", "Run diagnose + safe cleanup as one profile", RunSafeProfileCommand, "⟳", false, "Automation"));
        MaintenanceActions.Add(new("PDF REPORT", "Executive PDF of the last operation", ExportPdfCommand, "▤", false, "Automation"));
        MaintenanceActions.Add(new("SIGNED BUNDLE", "SHA-256 + HMAC manifest for reports", SignReportCommand, "◈", false, "Automation"));
        MaintenanceActions.Add(new("HISTORY EXPORT", "Export operation history (CSV/JSON)", ExportHistoryCsvCommand, "⇩", false, "Automation"));
        MaintenanceActions.Add(new("BENCHMARK", "Before/after performance snapshot", BenchmarkCommand, "◷", false, "Automation"));
        MaintenanceActions.Add(new("SCHEDULED RUNS", "List WinTune scheduled tasks", ListSchedulesCommand, "◴", false, "Automation"));
        MaintenanceActions.Add(new("CUSTOM TARGET", "Register a cache folder you own", RegisterCustomTargetCommand, "＋", false, "Automation"));
        MaintenanceActions.Add(new("CHECK LICENSE", "Re-read the installed license and tier", RefreshLicenseCommand, "◆", false, "Automation"));
        MaintenanceActions.Add(new("INSTALL LICENSE", "Install a WT1 key from the clipboard", InstallLicenseCommand, "＋", false, "Automation"));
        MaintenanceActions.Add(new("REMOVE LICENSE", "Remove the installed license key", RemoveLicenseCommand, "－", false, "Automation"));
        MaintenanceActions.Add(new("HISTORY JSON", "Export the operation history as JSON", ExportHistoryJsonCommand, "⇩", false, "Automation"));

        // One list for busy-state refresh. The previous inline list omitted every Pro command, so their tiles
        // stayed visually enabled during an operation and then silently did nothing.
        _allCommands = MaintenanceActions.Select(a => a.Command)
            .Concat(new ICommand[]
            {
                RefreshCommand, OpenReportsCommand, OpenDataCommand, AboutCommand, CancelCommand,
                InstallLicenseCommand, RemoveLicenseCommand, RefreshLicenseCommand, ExportPdfCommand,
                SignReportCommand, ExportHistoryCsvCommand, ExportHistoryJsonCommand, BenchmarkCommand,
                RunSafeProfileCommand, ListSchedulesCommand, RegisterCustomTargetCommand,
                ShowMoreHistoryCommand, ToggleThemeCommand, ChooseThemeCommand,
                ApplyReportsDirectoryCommand, ResetReportsDirectoryCommand
            })
            .Distinct()
            .ToList();

        UpdateFilteredActions();

        foreach (var tool in new[] { "Task Manager","Device Manager","Services","Event Viewer","Disk Management","Resource Monitor","Reliability Monitor","System Information","Windows Terminal","PowerShell","Command Prompt","Registry Editor","Control Panel","Windows Security" }) AdvancedToolNames.Add(tool);
        LoadHistory();
        LoadInitialInventory();
    }

    private void LoadInitialInventory()
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var startups = _services.Startup.ReadQuickInventory();
            StartupItems.Clear();
            foreach (var item in startups) StartupItems.Add(item);
        }
        catch (Exception ex)
        {
            _services.Logger.Warn("Startup inventory could not be read", new { error = ex.Message });
        }

        try
        {
            PopulateDriveStorageItems();
        }
        catch (Exception ex)
        {
            _services.Logger.Warn("Drive storage summary could not be loaded", new { error = ex.Message });
        }

        try
        {
            PopulateInitialDiagnosticFindings();
        }
        catch (Exception ex)
        {
            _services.Logger.Warn("Baseline findings could not be computed", new { error = ex.Message });
        }

        SurfaceAuditLogFailure();
        _services.Logger.Info("Startup inventory loaded", new { milliseconds = stopwatch.ElapsedMilliseconds });
    }

    private void PopulateInitialDiagnosticFindings()
    {
        var list = new List<DiagnosticFinding>();
        try
        {
            var drives = _snapshot.Disks;
            var anyFull = false;
            var driveIdx = 0;
            foreach (var drive in drives)
            {
                driveIdx++;
                if (drive.UsedPercent >= 90)
                {
                    anyFull = true;
                    list.Add(new($"DRV-{driveIdx}", DiagnosticSeverity.Warning, $"Drive {drive.Name} Capacity High", $"{drive.UsedPercent:0.0}% used ({CleanupService.FormatBytes(drive.FreeBytes)} free).", "Run Cleanup or Storage analysis to reclaim disk space."));
                }
            }
            if (!anyFull && drives.Count > 0)
            {
                list.Add(new("DRV-OK", DiagnosticSeverity.Success, "Storage Volume Health Good", $"All {drives.Count} fixed drive(s) have normal storage capacity.", "Periodic maintenance keeps drives running efficiently."));
            }

            if (_snapshot.MemoryUsedPercent >= 90)
            {
                list.Add(new("MEM-HIGH", DiagnosticSeverity.Warning, "High Memory Pressure", $"{_snapshot.MemoryUsedPercent:0.0}% of {CleanupService.FormatBytes(_snapshot.TotalMemoryBytes)} physical RAM is allocated.", "Close unused memory-intensive background applications."));
            }

            if (CheckRebootPendingQuick())
            {
                list.Add(new("SYS-REBOOT", DiagnosticSeverity.Warning, "Windows Restart Pending", "Windows Update or Component-Based Servicing has queued a restart.", "Restart your computer to finalize component updates."));
            }

            if (!_snapshot.IsAdministrator)
            {
                list.Add(new("SEC-STDUSER", DiagnosticSeverity.Info, "Standard User Mode (UAC Protected)", "WinTune is operating with least privilege. Per-operation UAC elevation is requested only when required.", "Elevated repair actions trigger standard Windows UAC confirmation."));
            }
        }
        catch (Exception ex)
        {
            _services.Logger.Warn("Baseline findings could not be computed", new { error = ex.Message });
        }

        if (list.Count > 0)
        {
            OperationFindings.Clear();
            foreach (var f in list) OperationFindings.Add(f);
            FindingSummary = $"{list.Count} baseline finding(s) • Ready for diagnosis";
        }
    }

    private bool CheckRebootPendingQuick()
    {
        try
        {
            using var cbs = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            if (cbs != null) return true;
            using var wu = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            if (wu != null) return true;
        }
        catch (Exception ex)
        {
            _services.Logger.Warn("Restart-pending state could not be read", new { error = ex.Message });
        }
        return false;
    }

    private void PopulateDriveStorageItems()
    {
        var drives = _services.Storage.GetDriveStorageItems();
        if (drives.Count > 0)
        {
            Findings.Clear();
            foreach (var drive in drives) Findings.Add(drive);
        }
    }

    public async Task RefreshAsync() => await RunLocalActionAsync("Refresh system", async (ctx, ct) => { _snapshot = _services.SystemHealth.GetSnapshot(); RefreshMetrics(); Raise(nameof(OsLabel)); Raise(nameof(UptimeLabel)); Raise(nameof(DeviceLabel)); ctx.Log(DiagnosticSeverity.Success, "System information refreshed."); return ctx.Complete(OperationResultKind.Completed, "System information refreshed."); }, false);
    public async Task FullCheckAsync()
    {
        await RunCatalogOperationAsync("full-check");
        if (_services.Startup.LastInventory.Count > 0)
        {
            StartupItems.Clear();
            foreach (var item in _services.Startup.LastInventory) StartupItems.Add(item);
        }
        PopulateDriveStorageItems();
    }
    private Task SafeMaintenanceAsync() => RunCatalogOperationAsync("safe-maintenance", Approvals(0, "Safe Maintenance will only remove approved cache/temp content. User documents, passwords, cookies and Docker volumes are excluded. Continue?"));
    private Task CleanAsync() => RunCatalogOperationAsync("cleanup-safe", Approvals(0, "Clean approved temporary/cache files. Locked files are skipped. Continue?"));
    private Task DeepCleanupAsync() => RunCatalogOperationAsync("cleanup-deep", Approvals(2, "Deep cleanup removes broader Windows temp/update-cache content and runs DISM component cleanup. A restore point is attempted first, and the component-store cleanup is a separate step. Continue?"));
    private Task RecycleBinAsync() => RunCatalogOperationAsync("recycle-bin", Approvals(0, "Empty the Windows Recycle Bin across all local fixed drives. Deleted items cannot be restored from the Recycle Bin afterward (irreversible, no rollback). Continue?"));
    private async Task BrowserCleanupAsync() { await RunCatalogOperationAsync("browser-cleanup", Approvals(0, "Close Edge/Chrome/Brave/Firefox first. Only known cache directories are removed; passwords, cookies and history are not deleted. Continue?")); }
    private async Task DeveloperCleanupAsync() { await RunLocalActionAsync("Developer cache analysis", _services.Developer.AnalyzeAsync, false); if (!IsBusy && Confirm(Approvals(0, "Clean detected developer caches only? Source folders and project data are not targeted."), "Developer Cleanup")) await RunCatalogOperationAsync("developer-cleanup"); }
    private async Task DockerAsync()
    {
        await RunLocalActionAsync("Docker storage analysis", _services.Docker.AnalyzeAsync, false);
        var summary = _services.Docker.LastSummary;
        var prompt = string.IsNullOrWhiteSpace(summary)
            ? "Run Docker safe prune? This removes stopped containers, unused networks, dangling images and unused build cache. Docker volumes are NOT touched."
            : $"Run Docker safe prune ({summary})? This removes stopped containers, unused networks, dangling images and unused build cache. Docker volumes are NOT touched.";
        if (!IsBusy && Confirm(Approvals(0, prompt), "Docker Cleanup"))
            await RunCatalogOperationAsync("docker-prune");
    }
    private Task PerformanceAsync() => RunLocalActionAsync("Performance analysis", _services.Performance.AnalyzeAsync, false);
    private Task WindowsRepairAsync() => RunCatalogOperationAsync("repair-windows", Approvals(4, "Run DISM RestoreHealth and SFC /scannow. This can take time and may change system components. The steps cannot be combined because a failure in one must not silently skip the others. Continue?"));
    private Task WindowsUpdateAsync() => RunCatalogOperationAsync("repair-windows-update", Approvals(4, "Reset the Windows Update store/services. WinTune will attempt rollback if the store rename fails, and the rollback steps each need their own approval. Continue?"));
    private Task NetworkRepairAsync() => RunCatalogOperationAsync("repair-network", Approvals(1, "Diagnose the network, then flush DNS and renew DHCP in a single elevated step. This is escalation level 2 and is the right first step. Continue?"));

    /// <summary>
    /// Runs the network repair ladder: read-only diagnosis, then DNS/DHCP repair, escalating to a Winsock and
    /// TCP/IP reset only when the diagnosis says that is warranted.
    /// </summary>
    /// <remarks>
    /// The reset is still reachable — it is a level on the ladder, not a removed feature — but it can no longer
    /// be the first thing someone clicks when their internet is slow. Each level is diagnosed before the next is
    /// considered, and a working weak repair stops the walk entirely.
    /// </remarks>
    private Task EscalateRepairAsync() => RunLocalActionAsync("Network repair escalation", async (ctx, ct) =>
        await RepairEscalationService.EscalateAsync(
            "Network",
            EscalationLevel.SystemReset,
            (level, c, token) => level switch
            {
                EscalationLevel.Diagnose => _services.Engine.ExecuteAsync("network-diagnose", token),
                EscalationLevel.NonDestructiveRepair or EscalationLevel.TargetedRepair
                    or EscalationLevel.RecoveryAssistedRepair => _services.Engine.ExecuteAsync("repair-network", token),
                _ => ExecuteEscalationResetAsync(c, token)
            },
            _services.Escalation,
            _services.Logger,
            ct), true, Approvals(1,
            "WinTune will diagnose the network first, then try DNS/DHCP repair. " +
            "A Winsock and TCP/IP reset is escalation level 4 and only runs if the diagnosis shows the weaker steps are not enough. " +
            "The reset destroys custom network filtering and requires a Windows restart. Continue?"));

    /// <summary>
    /// Runs the escalation-only network reset after showing the preview the engine enumerated.
    /// </summary>
    /// <remarks>
    /// The ladder used to call the network service directly, which meant the one critical operation it can reach
    /// skipped preconditions, preview, approval, governance and verification. Routing every level through the
    /// engine restores the contract; the preview is shown here because the reset is destructive even though the
    /// ladder has already decided it is justified.
    /// </remarks>
    private async Task<OperationResult> ExecuteEscalationResetAsync(OperationContext ctx, CancellationToken ct)
    {
        if (!_services.Catalog.TryGet("reset-network", out var operation))
            return ctx.Complete(OperationResultKind.Failed, "The network reset operation is not registered, so the ladder cannot continue.");

        var contract = _services.Catalog.ResolveContract(operation);
        if (!contract.SupportsPreview)
            return ctx.Complete(OperationResultKind.Failed,
                "The network reset is critical but cannot show what it would change, so it will not run. This is a product defect.");

        var preview = await _services.Engine.PreviewAsync(contract.Id, ct);
        var body = contract.BuildConsentText(preview)
            + Environment.NewLine + Environment.NewLine
            + "This reset is escalation level 4 and is offered only because the diagnosis recommends it. Windows must restart afterwards. Continue?";
        if (!_dialogs.Confirm(body, contract.DisplayName, destructive: true))
        {
            ctx.Log(DiagnosticSeverity.Warning, "The user declined the network reset after seeing its preview. Nothing was changed.");
            return ctx.Complete(OperationResultKind.Cancelled, "The network reset was declined after the preview. Nothing was changed.");
        }

        return await _services.Engine.ExecuteAsync(operation, preview, ct);
    }
    private Task OptimizeAsync() => RunCatalogOperationAsync("optimize-drives", Approvals(1, "Let Windows analyze and perform media-aware drive optimization on every fixed drive in a single elevated step. Continue?"));
    private async Task StorageAsync()
    {
        await RunLocalActionAsync("Storage analysis", _services.Storage.AnalyzeAsync, false);
        PopulateDriveStorageItems();
    }
    private Task LargeFilesAsync() => ScanStorageAsync(false);
    private Task DuplicatesAsync() => ScanStorageAsync(true);
    private Task ScanStorageAsync(bool duplicates) => RunLocalActionAsync(
        duplicates ? "Duplicate file scan" : "Large file scan",
        async (ctx, ct) =>
        {
            var roots = DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                .Select(d => d.Name)
                .ToArray();
            if (roots.Length == 0)
                roots = new[] { Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\" };

            var items = new List<StorageItem>();
            foreach (var root in roots)
            {
                ct.ThrowIfCancellationRequested();
                ctx.Step($"Scanning {root}");
                var found = duplicates
                    ? await _services.Storage.FindDuplicatesAsync(root, 10 * 1024 * 1024, 150, ct, scanned => ctx.Step($"Scanning {root} ({scanned:N0} files scanned)"))
                    : await _services.Storage.FindLargeFilesAsync(root, 1L * 1024 * 1024 * 1024, 150, ct, scanned => ctx.Step($"Scanning {root} ({scanned:N0} files scanned)"));
                items.AddRange(found);
            }
            var top = items.OrderByDescending(x => x.SizeBytes).Take(150).ToArray();
            Findings.Clear();
            foreach (var item in top) Findings.Add(item);
            ctx.Log(DiagnosticSeverity.Success, $"Scan found {top.Length} review item(s) across {roots.Length} fixed drive(s). Nothing was deleted.");
            return ctx.Complete(OperationResultKind.Information,
                duplicates ? $"Duplicate scan completed: {top.Length} review items." : $"Large-file scan completed: {top.Length} files over 1 GB.");
        });
    private Task DevicesAsync() => RunLocalActionAsync("Device health", _services.Peripherals.DiagnoseAsync, false);
    private Task AudioAsync() => RunCatalogOperationAsync("repair-audio", Approvals(1, "Restart Windows Audio and Audio Endpoint Builder services in a single elevated step. Continue?"));
    private Task BluetoothAsync() => RunCatalogOperationAsync("repair-bluetooth", Approvals(1, "Restart Bluetooth Support Service. Continue?"));
    private Task PrinterAsync() => RunCatalogOperationAsync("repair-printer", Approvals(1, "Restart Print Spooler and clear queued .spl/.shd spool files in a single elevated session. Existing queued print jobs will be removed. Continue?"));
    private async Task StartupAsync()
    {
        await RunLocalActionAsync("Startup analysis", _services.Startup.AnalyzeAsync, false);
        StartupItems.Clear();
        foreach (var item in _services.Startup.LastInventory) StartupItems.Add(item);
    }
    private Task SecurityPostureAsync() => RunCatalogOperationAsync("security-posture");
    private Task ScheduledTasksAsync() => RunCatalogOperationAsync("scheduled-tasks");
    private Task ServiceInventoryAsync() => RunCatalogOperationAsync("service-inventory");
private Task StorageHealthAsync() => RunCatalogOperationAsync("storage-health");
    private Task NetworkConfigurationAsync() => RunCatalogOperationAsync("network-configuration");
    private Task BatteryHistoryAsync() => RunCatalogOperationAsync("battery-history");
    private Task SleepConfigurationAsync() => RunCatalogOperationAsync("sleep-configuration");
    private Task ThermalAsync() => RunCatalogOperationAsync("thermal");
    private Task CrashHistoryAsync() => RunCatalogOperationAsync("crash-diagnostics");
    private Task HardwareErrorsAsync() => RunCatalogOperationAsync("hardware-errors");
    private Task UpdateHealthAsync() => RunCatalogOperationAsync("update-health");
    private Task SupportStatusAsync() => RunCatalogOperationAsync("support-status");
    private Task WindowsErrorsAsync() => RunLocalActionAsync("Windows error analysis", _services.Events.DiagnoseRecentErrorsAsync, false);
    private Task PowerAsync() => RunLocalActionAsync("Power diagnostics", _services.Power.DiagnoseAsync, false);
    private Task BatteryReportAsync() => RunLocalActionAsync("Battery report", _services.Power.CreateBatteryReportAsync, false);

    /// <summary>
    /// Runs a catalog operation through the engine, by id.
    /// </summary>
    /// <remarks>
    /// This is the only path a state-changing cockpit action should use. The engine is what applies
    /// preconditions, refuses an unpreviewable destructive operation, and verifies the result afterwards; calling
    /// a service directly skips all three. Resolving the operation by id rather than by its on-screen label also
    /// removes a class of defect that is invisible until it matters: a label that drifts from the catalog name
    /// makes the preview lookup fail, and the lookup then returns "continue" — so a critical repair runs with no
    /// confirmation against a real enumeration. Every destructive action previously reachable from the interface
    /// without a preview reached it that way.
    /// <para>
    /// The preview displayed for consent is passed into the engine, so the set the user approved is the set that
    /// is acted on rather than a second enumeration taken moments later.
    /// </para>
    /// </remarks>
    internal async Task RunCatalogOperationAsync(string catalogId, string? confirmation = null)
    {
        if (!_services.Catalog.TryGet(catalogId, out var operation))
        {
            OperationStatus = $"No WinTune operation is registered as '{catalogId}'.";
            return;
        }
        var contract = _services.Catalog.ResolveContract(operation);
        if (confirmation is not null && !Confirm(confirmation, contract.DisplayName)) return;

        if (!await _operationGate.WaitAsync(0))
        {
            OperationStatus = "Another operation is already running. Wait for it to finish or press CANCEL.";
            return;
        }
        IsBusy = true; RaiseAllCommands(); ClearConsole();
        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        var ctx = Begin(contract.DisplayName);
        OperationPreview? approved = null;

        try
        {
            if (contract.Risk >= OperationRisk.Destructive)
            {
                if (!contract.SupportsPreview)
                {
                    _dialogs.Warn(
                        $"{contract.DisplayName} is classified as {contract.RiskLabel.ToLowerInvariant()} but cannot show what it would change, so it will not run. This is a product defect, not something to work around.",
                        "WinTune");
                    Finish(ctx.Complete(OperationResultKind.Failed,
                        $"{contract.DisplayName} was refused because it cannot show what it would change."));
                    return;
                }

                approved = await _services.Engine.PreviewAsync(contract.Id, _operationCts.Token);
                var body = contract.BuildConsentText(approved) + Environment.NewLine + Environment.NewLine + "Continue?";
                if (!_dialogs.Confirm(body, contract.DisplayName, destructive: true))
                {
                    ctx.Log(DiagnosticSeverity.Warning, "The user declined after seeing the preview. Nothing was changed.");
                    Finish(ctx.Complete(OperationResultKind.Cancelled, "Cancelled before any change was made."));
                    return;
                }
            }

            Finish(await _services.Engine.ExecuteAsync(operation, approved, _operationCts.Token));
        }
        catch (OperationCanceledException ex) { ctx.Log(DiagnosticSeverity.Warning, ex.Message + " Work may be partial; run the operation again to verify state before trusting the outcome."); Finish(ctx.Complete(OperationResultKind.Cancelled, "Operation was cancelled. Run it again to verify the system state.")); }
        catch (TimeoutException ex) { ctx.Log(DiagnosticSeverity.Error, ex.Message); Finish(ctx.Complete(OperationResultKind.UserActionRequired, "The operation timed out. The underlying Windows task may still be running; review the operation log before retrying.")); }
        catch (Exception ex) { Fail(ctx, ex); }
        finally
        {
            try { _operationCts?.Dispose(); } catch { /* cancel/disposal race is harmless */ }
            _operationCts = null;
            _operationGate.Release(); IsBusy = false; RaiseAllCommands();
        }
    }

    /// <summary>
    /// Runs a self-contained local action that is not a catalog operation — exporting a report, installing a
    /// licence, refreshing a view.
    /// </summary>
    /// <remarks>
    /// Reserved for actions that change nothing outside WinTune's own data directory. Anything that touches
    /// Windows, files or settings belongs in <see cref="RunCatalogOperationAsync"/>, so that preconditions,
    /// the preview gate and verification apply. Passing a state-changing delegate here is how an operation
    /// escapes the contract, and the display-name lookup in the old preview path failed open exactly that way.
    /// </remarks>
    internal async Task RunLocalActionAsync(string name, Func<OperationContext, CancellationToken, Task<OperationResult>> action, bool confirm = false, string? confirmation = null)
    {
        if (confirm && confirmation is not null && !Confirm(confirmation, name)) return;
        if (!await _operationGate.WaitAsync(0))
        {
            OperationStatus = "Another operation is already running. Wait for it to finish or press CANCEL.";
            return;
        }
        IsBusy = true; RaiseAllCommands(); ClearConsole();
        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        var ctx = Begin(name);

        try
        {
            Finish(await action(ctx, _operationCts.Token));
        }
        catch (OperationCanceledException ex) { ctx.Log(DiagnosticSeverity.Warning, ex.Message); Finish(ctx.Complete(OperationResultKind.Cancelled, "Operation was cancelled.")); }
        catch (TimeoutException ex) { ctx.Log(DiagnosticSeverity.Error, ex.Message); Finish(ctx.Complete(OperationResultKind.UserActionRequired, "The operation timed out.")); }
        catch (Exception ex) { Fail(ctx, ex); }
        finally
        {
            try { _operationCts?.Dispose(); } catch { /* cancel/disposal race is harmless */ }
            _operationCts = null;
            _operationGate.Release(); IsBusy = false; RaiseAllCommands();
        }
    }

    private OperationContext Begin(string title)
    {
        OperationStatus = title;
        LastResult = "RUNNING";
        Reclaimed = "—";
        FindingSummary = "Working…";
        CurrentStage = title;
        StartTimer();
        var ctx = new OperationContext(title, _services.Logger);
        ctx.EventRaised += OnEventRaised;
        ctx.Log(DiagnosticSeverity.Info, $"Operation {ctx.Id} started.");
        return ctx;
    }

    private void OnEventRaised(DiagnosticEvent e)
    {
        _pendingEvents.Enqueue(e);
        ScheduleDispatch();
    }

    private void ScheduleDispatch()
    {
        var app = Application.Current;
        if (app is null)
        {
            FlushPendingEvents();
            return;
        }
        if (Interlocked.CompareExchange(ref _dispatchScheduled, 1, 0) == 0)
        {
            app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, FlushPendingEvents);
        }
    }

    private void FlushPendingEvents()
    {
        _dispatchScheduled = 0;
        var added = 0;
        while (_pendingEvents.TryDequeue(out var e) && added++ < 200)
        {
            var msg = e.Message;
            ConsoleLines.Add($"{e.Timestamp:HH:mm:ss}  {msg}");

            var stage = CurrentStage;
            if (msg.StartsWith("→ ", StringComparison.Ordinal))
            {
                stage = msg[2..].Trim();
                CurrentStage = stage;
            }

            string summary = msg;
            string? details = null;
            var newlineIdx = msg.IndexOf('\n');
            if (newlineIdx > 0)
            {
                summary = msg[..newlineIdx].Trim();
                details = msg[(newlineIdx + 1)..].Trim();
            }
            else if (msg.Length > 90)
            {
                var colonIdx = msg.IndexOf(": ", StringComparison.Ordinal);
                if (colonIdx > 15 && colonIdx < 60)
                {
                    summary = msg[..colonIdx].Trim();
                    details = msg[(colonIdx + 2)..].Trim();
                }
            }

            var entry = new LiveActivityEntry(e.Timestamp, e.Severity, stage, summary, details);
            LiveActivities.Add(entry);
        }

        while (ConsoleLines.Count > 500) ConsoleLines.RemoveAt(0);
        while (LiveActivities.Count > 300) LiveActivities.RemoveAt(0);

        if (!_pendingEvents.IsEmpty)
        {
            ScheduleDispatch();
        }
    }

    private void StartTimer()
    {
        _operationStopwatch = System.Diagnostics.Stopwatch.StartNew();
        OperationDuration = "00:00";
        var app = Application.Current;
        if (app is not null)
        {
            _durationTimer?.Stop();
            _durationTimer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromSeconds(1),
                System.Windows.Threading.DispatcherPriority.Normal,
                (_, _) =>
                {
                    if (_operationStopwatch is not null)
                    {
                        var elapsed = _operationStopwatch.Elapsed;
                        OperationDuration = $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";
                    }
                },
                app.Dispatcher);
            _durationTimer.Start();
        }
    }

    private void StopTimer()
    {
        _durationTimer?.Stop();
        _durationTimer = null;
        if (_operationStopwatch is not null)
        {
            _operationStopwatch.Stop();
            var elapsed = _operationStopwatch.Elapsed;
            OperationDuration = $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";
        }
    }

    /// <summary>
    /// Adds one visible warning when the audit log could not be written.
    /// </summary>
    /// <remarks>
    /// The log write is best-effort so it can never crash a repair, but an incomplete audit trail is exactly the
    /// kind of silent degradation this product must not hide. It is surfaced once, not on every line.
    /// </remarks>
    private void SurfaceAuditLogFailure()
    {
        if (_auditFailureSurfaced || !_services.Logger.HasWriteFailures) return;
        _auditFailureSurfaced = true;

        OperationFindings.Insert(0, new DiagnosticFinding(
            "LOG-001", DiagnosticSeverity.Warning,
            "The local audit log could not be written",
            $"WinTune could not append to its audit log. {_services.Logger.LastWriteFailure}",
            "Check that the WinTune data folder is writable and has free space. Reports and history may also be incomplete."));
        FindingSummary = string.IsNullOrEmpty(FindingSummary)
            ? "The local audit log could not be written."
            : $"Audit log warning • {FindingSummary}";
    }

    private void Finish(OperationResult result)
    {
        StopTimer();
        FlushPendingEvents();
        CurrentStage = "Completed";
        OperationStatus = result.RebootRequired ? "Completed • reboot required" : "Completed";
        if (result.Findings.Count > 0 || IsDiagnosticOperation(result.Name))
        {
            OperationFindings.Clear();
            foreach (var finding in result.Findings) OperationFindings.Add(finding);
            FindingSummary = result.Findings.Count == 0 ? "No findings requiring attention." : $"{result.Findings.Count} finding(s) • {result.Findings.Count(f => f.Severity == DiagnosticSeverity.Error)} error(s) • {result.Findings.Count(f => f.Severity == DiagnosticSeverity.Warning)} warning(s)";
            // Reassess with the findings in hand: the band must reflect what the operation actually found,
            // not just the three metrics the hardware snapshot covers.
            ApplyStatus(_services.Status.Assess(_services.SystemHealth.GetSnapshot(), result.Findings.ToArray()));
        }
        UpdateSubsystemTiles(result);
        SurfaceAuditLogFailure();
        LastResult = result.Kind switch
        {
            OperationResultKind.Fixed => "FIXED",
            OperationResultKind.Completed => "COMPLETED",
            OperationResultKind.PartialSuccess => "PARTIAL",
            OperationResultKind.UserActionRequired => "USER ACTION REQUIRED",
            OperationResultKind.Information => "INFORMATION",
            OperationResultKind.Cancelled => "CANCELLED",
            OperationResultKind.RolledBack => "ROLLED BACK",
            _ => "FAILED"
        };
        // The specific state, not just pass or fail, so the header can say "restart required" or "partly".
        OperationStatus = result.StateLabel.ToUpperInvariant();
        CurrentStage = result.StateLabel;
        Reclaimed = result.ReclaimedBytes.HasValue ? CleanupService.FormatBytes(result.ReclaimedBytes.Value) : "—";
        _lastCompletedResult = result;
        try
        {
            var report = _services.Reports.Save(result);
            ConsoleLines.Add($"Report saved: {report}");
            LiveActivities.Add(new LiveActivityEntry(DateTimeOffset.Now, DiagnosticSeverity.Success, "Report", $"Report saved: {System.IO.Path.GetFileName(report)}", report));
        }
        catch (Exception ex)
        {
            // A report that was not written is a visible failure, not a line in a collection the window does
            // not bind. The result itself is still recorded in history, so the user has something to act on.
            _services.Logger.Error("Report could not be saved", ex);
            ConsoleLines.Add($"Report save failed: {ex.Message}");
            LiveActivities.Add(new LiveActivityEntry(DateTimeOffset.Now, DiagnosticSeverity.Error, "Report",
                "The report could not be saved.", ex.Message));
            OperationFindings.Insert(0, new DiagnosticFinding(
                "RPT-001", DiagnosticSeverity.Warning, "The report could not be saved", ex.Message,
                "The operation result is still shown here and recorded in history. Check free space and write access to the reports folder."));
            FindingSummary = $"Report not saved • {ex.Message}";
        }
        UpdateSubsystemsFromResult(result);
        LoadHistory();
    }

    private void UpdateSubsystemsFromResult(OperationResult result)
    {
        var tone = result.Kind switch
        {
            OperationResultKind.Fixed or OperationResultKind.Completed => ToneKeys.Good,
            OperationResultKind.Information => ToneKeys.Neutral,
            OperationResultKind.UserActionRequired => ToneKeys.Warning,
            _ => ToneKeys.Bad
        };

        var name = result.Name.ToLowerInvariant();
        if (name.Contains("network") || name.Contains("internet"))
        {
            NetworkStatusSummary = $"{result.Kind}: {result.Summary}";
            NetworkTone = tone;
        }
        else if (name.Contains("security"))
        {
            SecurityStatusSummary = $"{result.Kind}: {result.Summary}";
            SecurityTone = tone;
        }
        else if (name.Contains("storage") || name.Contains("disk") || name.Contains("clean"))
        {
            StorageStatusSummary = $"{result.Kind}: {result.Summary}";
            StorageTone = tone;
        }
        else if (name.Contains("power") || name.Contains("battery"))
        {
            PowerStatusSummary = $"{result.Kind}: {result.Summary}";
            PowerTone = tone;
        }
        else if (name.Contains("repair") || name.Contains("service") || name.Contains("audio") || name.Contains("spooler") || name.Contains("printer"))
        {
            ServicesStatusSummary = $"{result.Kind}: {result.Summary}";
            ServicesTone = tone;
        }
    }

    private static bool IsDiagnosticOperation(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower.Contains("check") || lower.Contains("diagnos") || lower.Contains("health") || lower.Contains("analysis") || lower.Contains("errors");
    }

    private void Fail(OperationContext ctx, Exception ex)
    {
        StopTimer();
        FlushPendingEvents();
        CurrentStage = "Failed";
        _services.Logger.Error($"Operation {ctx.Id} failed", ex);
        ctx.Log(DiagnosticSeverity.Error, ex.Message);
        Finish(ctx.Complete(OperationResultKind.Failed, "The operation failed unexpectedly. Review the report and log."));
    }

    private void UpdateFilteredActions()
    {
        FilteredActions.Clear();
        var matchAll = string.Equals(_selectedCategory, "ALL", StringComparison.OrdinalIgnoreCase);
        var query = _actionSearchText.Trim();

        foreach (var item in MaintenanceActions)
        {
            if (!matchAll && !string.Equals(item.Category, _selectedCategory, StringComparison.OrdinalIgnoreCase)) continue;
            if (query.Length > 0
                && !item.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !item.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !item.Category.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;

            FilteredActions.Add(item);
        }

        Raise(nameof(HasFilteredActions));
    }

    private void RaiseEmptyStates()
    {
        Raise(nameof(HasConsoleLines));
        Raise(nameof(HasLiveActivities));
        Raise(nameof(HasOperationFindings));
        Raise(nameof(HasReviewItems));
        Raise(nameof(HasStartupItems));
        Raise(nameof(HasHistory));
    }

    private void TrackEmptyStates()
    {
        ConsoleLines.CollectionChanged += (_, _) => Raise(nameof(HasConsoleLines));
        LiveActivities.CollectionChanged += (_, _) => Raise(nameof(HasLiveActivities));
        OperationFindings.CollectionChanged += (_, _) => Raise(nameof(HasOperationFindings));
        Findings.CollectionChanged += (_, _) => Raise(nameof(HasReviewItems));
        StartupItems.CollectionChanged += (_, _) => Raise(nameof(HasStartupItems));
        History.CollectionChanged += (_, _) => Raise(nameof(HasHistory));
    }

    private void ClearConsole()
    {
        while (_pendingEvents.TryDequeue(out _)) { }
        ConsoleLines.Clear();
        LiveActivities.Clear();
        CurrentStage = "Preparing…";
        OperationStatus = "Preparing…";
        LastResult = "READY";
        FindingSummary = "Preparing operation…";
    }

    /// <summary>
    /// Publishes a status report to the interface. Findings from a completed diagnosis are folded in, so a
    /// problem found by a subsystem the snapshot does not cover still raises the band.
    /// </summary>
    private void ApplyStatus(SystemStatusReport report)
    {
        var withReboot = _services.Status.WithPendingReboot(report);
        StatusReport = withReboot;
        _statusBand = withReboot.Band;
        StatusBandLabel = withReboot.BandLabel.ToUpperInvariant();
        StatusSummary = withReboot.Summary;
        // The tile is narrow, so the headline is the worst single fact rather than the whole sentence.
        var worst = withReboot.Evidence
            .Where(e => e.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error)
            .OrderByDescending(e => e.Severity)
            .ThenBy(e => e.Category, StringComparer.Ordinal)
            .FirstOrDefault();
        StatusHeadline = worst is null
            ? withReboot.HasEvidence ? "No actionable problems found" : "No assessment yet"
            : $"{worst.Category}: {worst.Observed}";
        Raise(nameof(StatusTone));
        Raise(nameof(StatusBand));
        Raise(nameof(StatusReport));
    }

    private void RefreshMetrics()
    {
        ApplyStatus(_services.Status.Assess(_snapshot, OperationFindings.Count > 0 ? OperationFindings.ToArray() : null));
        var sys = _snapshot.Disks.FirstOrDefault(d => string.Equals(d.Root, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase));
        SystemDrive = sys?.Root ?? "—";
        SystemFree = sys is null ? "—" : CleanupService.FormatBytes(sys.FreeBytes);
        Memory = $"{_snapshot.MemoryUsedPercent:0}%";
        AdminStatus = _snapshot.IsAdministrator ? "YES" : "NO";

        StorageStatusSummary = sys is null ? $"{_snapshot.Disks.Count} fixed drives" : $"{sys.Root} ({sys.UsedPercent:0}% used, {SystemFree} free)";
        StorageTone = sys is null ? ToneKeys.Neutral : sys.UsedPercent >= 90 ? ToneKeys.Bad : sys.UsedPercent >= 80 ? ToneKeys.Warning : ToneKeys.Good;

        ServicesStatusSummary = _snapshot.IsAdministrator ? "High integrity • Full service control" : "Standard user • UAC per operation";
        ServicesTone = _snapshot.IsAdministrator ? ToneKeys.Good : ToneKeys.Neutral;

        // Network and Security are deliberately not assigned here: a metrics refresh is not a diagnosis, and
        // claiming either is healthy without checking is the dishonesty the tiles used to carry.

        PowerStatusSummary = $"Uptime {UptimeLabel} • Normal";
        PowerTone = _snapshot.Uptime.TotalDays >= 21 ? ToneKeys.Warning : ToneKeys.Neutral;
    }
    private void LoadHistory()
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        History.Clear();
        foreach (var h in _services.Reports.ReadHistory(_historyLimit)) History.Add(h);
        ApplyHistoryFilter();
        _services.Logger.Info("History loaded", new { count = History.Count, limit = _historyLimit, milliseconds = stopwatch.ElapsedMilliseconds });
    }

    private void ApplyHistoryFilter()
    {
        HistoryView.Clear();
        var query = _historySearchText.Trim();
        foreach (var entry in History)
        {
            if (query.Length == 0
                || entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || entry.OperationId.Contains(query, StringComparison.OrdinalIgnoreCase)
                || entry.Summary.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                HistoryView.Add(entry);
            }
        }

        Raise(nameof(HasHistoryView));
        Raise(nameof(HistoryCountLabel));
        Raise(nameof(CanShowMoreHistory));
        if (ShowMoreHistoryCommand is RelayCommand more) more.RaiseCanExecuteChanged();
    }

    private void ShowMoreHistory()
    {
        _historyLimit = Math.Min(_historyLimit + 40, MaxHistoryLimit);
        LoadHistory();
    }

    private void ToggleTheme()
    {
        var next = ThemeManager.Next(ThemeManager.Current);
        // Routed through the settings service so the choice is written where every other preference is
        // written. Applying the theme without saving it would make the surface and the stored state disagree.
        var outcome = _services.Settings.SetTheme(next);
        ThemeLabel = ThemeManager.Describe(next);
        Raise(nameof(ThemeLabel));
        RefreshSettingsSurface();
        OperationStatus = outcome.Change == SettingsChange.Applied
            ? $"Theme changed to {ThemeLabel}."
            : $"{outcome.Message} {(outcome.NextAction ?? "")}".Trim();
    }

    /// <summary>
    /// Routes a synchronous command's fault into the local log and into the visible findings.
    /// </summary>
    /// <remarks>
    /// The async commands route faults through their own error handler. The relay commands have none, so a
    /// settings change that throws would otherwise surface as an unhandled exception with nothing on screen
    /// — which is exactly the "silent failure" this product refuses.
    /// </remarks>
    private void ReportCommandFailure(Exception ex)
    {
        _services.Logger.Error("Settings command failed", ex);
        LastResult = "FAILED";
        OperationFindings.Insert(0, new DiagnosticFinding(
            "CMD-002", DiagnosticSeverity.Error, "A settings change failed",
            $"{ex.GetType().Name}: {ex.Message}",
            "Try the change again. If it fails again, the local audit log has the detailed context."));
        FindingSummary = $"Settings failure • {ex.Message}";
        SettingsStatus = $"That change failed: {ex.Message}";
    }

    private void ChooseTheme(string? choice)
    {
        var parsed = choice?.ToUpperInvariant() switch
        {
            "DARK" => AppTheme.Dark,
            "LIGHT" => AppTheme.Light,
            _ => AppTheme.System
        };

        var outcome = _services.Settings.SetTheme(parsed);
        ThemeLabel = ThemeManager.Describe(parsed);
        Raise(nameof(ThemeLabel));
        RefreshSettingsSurface();
        SettingsStatus = outcome.Change == SettingsChange.Applied
            ? $"Theme is {ThemeLabel}. {outcome.Message}"
            : $"{outcome.Message} {outcome.NextAction}".Trim();
    }

    private void SetPipeCaptureSetting(bool enabled)
    {
        if (IsBusy)
        {
            // Refused rather than applied: changing the capture transport while an elevated operation runs
            // would make the setting and the running operation's transport disagree, and the user would have
            // no way to see which one the launch used.
            _pipeCaptureEnabled = _services.Settings.Current.UsePipeCapture;
            Raise(nameof(PipeCaptureEnabled));
            SettingsStatus = "Wait for the running operation to finish before changing the capture transport.";
            return;
        }

        try
        {
            var outcome = _services.Settings.SetPipeCapture(enabled);
            _pipeCaptureEnabled = _services.Settings.Current.UsePipeCapture;
            Raise(nameof(PipeCaptureEnabled));
            RefreshSettingsSurface();
            // The transport applies to the next elevated launch, not to one already running, and that is stated
            // rather than implied by silence.
            SettingsStatus = outcome.Change == SettingsChange.Applied
                ? $"{outcome.Message} It applies to the next elevated repair; one already running keeps its transport."
                : $"{outcome.Message} {outcome.NextAction}".Trim();
        }
        catch (Exception ex)
        {
            ReportCommandFailure(ex);
        }
    }

    private void ApplyReportsDirectory()
    {
        try
        {
            var outcome = _services.Settings.SetReportsDirectory(ReportsDirectoryText);
            // On a rejection the typed text stays in the box, so the user can correct it rather than retype it;
            // the surface is only rebuilt from the service when a value was actually applied.
            if (outcome.Change == SettingsChange.Applied) RefreshSettingsSurface();
            SettingsStatus = outcome.Change == SettingsChange.Applied
                ? $"{outcome.Message} Reports WinTune writes from now on go there."
                : $"{outcome.Message} {outcome.NextAction}".Trim();
        }
        catch (Exception ex)
        {
            ReportCommandFailure(ex);
        }
    }

    private void ResetReportsDirectory()
    {
        try
        {
            ReportsDirectoryText = string.Empty;
            var outcome = _services.Settings.SetReportsDirectory(string.Empty);
            RefreshSettingsSurface();
            SettingsStatus = outcome.Message;
        }
        catch (Exception ex)
        {
            ReportCommandFailure(ex);
        }
    }

    /// <summary>Rebuilds the settings surface from the settings service, so it never shows a stale value.</summary>
    private void RefreshSettingsSurface()
    {
        var current = _services.Settings.Current;
        SettingsThemeLabel = ThemeManager.Describe(current.Theme);
        _pipeCaptureEnabled = current.UsePipeCapture;
        ReportsDirectoryText = current.ReportsDirectory;
        SettingsFileLabel = _services.Settings.PreferencesFile;
        ReportsDirectorySummary = current.ReportsDirectory.Length == 0
            ? "Using the default reports folder."
            : $"Reports are written to {current.ReportsDirectory}.";
        Raise(nameof(PipeCaptureEnabled));
        Raise(nameof(ReportsDirectoryText));
        Raise(nameof(SettingsThemeLabel));
        Raise(nameof(SettingsFileLabel));
        Raise(nameof(ReportsDirectorySummary));
    }

    /// <summary>
    /// Updates the Network and Security tiles from a real diagnosis instead of asserting they are healthy.
    /// </summary>
    private void UpdateSubsystemTiles(OperationResult result)
    {
        var identity = $"{result.OperationId} {result.Name}";
        if (identity.Contains("network", StringComparison.OrdinalIgnoreCase))
        {
            NetworkStatusSummary = $"{result.StateLabel} • {result.Summary}";
            NetworkTone = ToneFor(result);
        }
        if (identity.Contains("security", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("defender", StringComparison.OrdinalIgnoreCase))
        {
            SecurityStatusSummary = $"{result.StateLabel} • {result.Summary}";
            SecurityTone = ToneFor(result);
        }
    }

    private static string ToneFor(OperationResult result) => result.Kind switch
    {
        OperationResultKind.Failed => ToneKeys.Bad,
        OperationResultKind.PartialSuccess or OperationResultKind.UserActionRequired => ToneKeys.Warning,
        _ => result.RebootRequired ? ToneKeys.Warning : ToneKeys.Good
    };

    // --- Pro tier surface ---------------------------------------------------

    /// <summary>
    /// Re-reads the local license and rebuilds the paid-feature list. Read-only and local: no network call.
    /// </summary>
    private void RefreshLicenseState()
    {
        var status = _services.Licensing.Current();
        LicenseTierLabel = status.TierLabel;
        LicenseDetail = status.Valid
            ? (status.Licensee is null ? "Verified locally. No activation server is contacted." : $"Licensed to {status.Licensee}. Verified locally.")
            : status.Reason;
        LicenseTone = status.Valid ? ToneKeys.Good : ToneKeys.Neutral;
        var nowUnlocked = status.Valid;
        if (_isProUnlocked != nowUnlocked)
        {
            _isProUnlocked = nowUnlocked;
            Raise(nameof(IsProUnlocked));
            Raise(nameof(IsFreeTier));
            Raise(nameof(ProBadge));
        }

        ProFeatures.Clear();
        foreach (var (title, description, required) in PaidFeatureList)
        {
            var featureUnlocked = _services.Licensing.IsUnlocked(required, out _);
            ProFeatures.Add(new ProFeatureEntry(title, description, featureUnlocked, featureUnlocked ? "Included" : "Pro"));
        }
    }

    /// <summary>The paid capabilities, in the order they appear in the cockpit.</summary>
    private static readonly (string Title, string Description, ProTier Required)[] PaidFeatureList =
    [
        ("Silent CLI & headless runs", "Run operations from a script, a scheduled task or CI with machine-readable exit codes.", ProTier.Pro),
        ("Custom runbook profiles", "Chain operations into a JSON sequence: diagnose, clean, repair, report.", ProTier.Pro),
        ("Scheduled maintenance", "Register a profile as a Windows scheduled task and forget about it.", ProTier.Pro),
        ("Custom cleanup targets", "Register a cache folder you own. The same safety checks still apply.", ProTier.Pro),
        ("Advanced duplicate scanning", "Scan extra roots, including network shares, for identical files.", ProTier.Pro),
        ("PDF executive reports", "A branded, printable summary of any operation.", ProTier.Pro),
        ("Benchmark snapshots", "Capture before/after performance to prove a maintenance run helped.", ProTier.Pro),
        ("Signed report bundles", "SHA-256 and HMAC manifest so an exported report set can be verified later.", ProTier.Pro),
        ("History export & report diff", "CSV and JSON exports, plus a comparison of what changed between two runs.", ProTier.Pro)
    ];

    private Task InstallLicenseAsync() => RunLocalActionAsync("Install license key", async (ctx, ct) =>
    {
        var key = System.Windows.Clipboard.ContainsText()
            ? System.Windows.Clipboard.GetText().Trim()
            : string.Empty;
        if (string.IsNullOrWhiteSpace(key))
        {
            ctx.Find(DiagnosticSeverity.Warning, "No key on the clipboard",
                "Copy your WT1- license key to the clipboard, then run Install License Key again.",
                "The key is verified on this machine; nothing is sent anywhere.");
            return ctx.Complete(OperationResultKind.UserActionRequired, "No license key was found on the clipboard.");
        }
        var result = _services.Licensing.Install(key);
        RefreshLicenseState();
        return result;
    });

    private Task RemoveLicenseAsync() => RunLocalActionAsync("Remove license key", async (ctx, ct) =>
    {
        var result = _services.Licensing.Uninstall();
        RefreshLicenseState();
        return result;
    });

    private Task RefreshLicenseAsync() => RunLocalActionAsync("Check license", (ctx, ct) =>
    {
        RefreshLicenseState();
        ctx.Log(DiagnosticSeverity.Info, $"{LicenseTierLabel}: {LicenseDetail}");
        return Task.FromResult(ctx.Complete(OperationResultKind.Information, LicenseDetail));
    });

    private Task ExportPdfAsync() => RunLocalActionAsync("PDF executive report", async (ctx, ct) =>
    {
        if (!_services.Licensing.IsUnlocked(ProTier.Pro, out var gate))
        {
            ctx.Find(DiagnosticSeverity.Warning, "Pro feature", gate, "Install a license key to unlock PDF reports.");
            return ctx.Complete(OperationResultKind.UserActionRequired, gate);
        }
        // The PDF is rendered from the last completed operation; with no run yet, generate one read-only report
        // so the user gets a real document rather than an error.
        var subject = _lastCompletedResult ?? await RunQuietFullCheckAsync(ctx, ct);
        return _services.PdfReports.Save(subject);
    });

    private Task SignReportAsync() => RunLocalActionAsync("Sign report bundle", async (ctx, ct) =>
    {
        if (!_services.Licensing.IsUnlocked(ProTier.Pro, out var gate))
        {
            ctx.Find(DiagnosticSeverity.Warning, "Pro feature", gate);
            return ctx.Complete(OperationResultKind.UserActionRequired, gate);
        }
        var directory = _services.Paths.ReportsDirectory;
        var files = Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".json" or ".html" or ".txt" or ".pdf").ToList()
            : [];
        if (files.Count == 0)
        {
            ctx.Find(DiagnosticSeverity.Warning, "No reports to sign", "Run an operation first so WinTune has report files to cover.");
            return ctx.Complete(OperationResultKind.Information, "There are no report files to sign yet.");
        }
        return _services.Signing.Sign(files, _lastCompletedResult?.OperationId ?? "unknown");
    });

    private Task ExportHistoryCsvAsync() => RunLocalActionAsync("Export history (CSV)", (ctx, ct) =>
    {
        var result = _services.HistoryExport.ExportCsv();
        if (result.Kind == OperationResultKind.Completed) RefreshLicenseState();
        return Task.FromResult(result);
    });

    private Task ExportHistoryJsonAsync() => RunLocalActionAsync("Export history (JSON)", (ctx, ct) =>
    {
        var result = _services.HistoryExport.ExportJson();
        if (result.Kind == OperationResultKind.Completed) RefreshLicenseState();
        return Task.FromResult(result);
    });

    private Task BenchmarkAsync() => RunLocalActionAsync("Performance snapshot", async (ctx, ct) =>
    {
        if (!_services.Licensing.IsUnlocked(ProTier.Pro, out var gate))
        {
            ctx.Find(DiagnosticSeverity.Warning, "Pro feature", gate, "Install a license key to unlock benchmark mode.");
            return ctx.Complete(OperationResultKind.UserActionRequired, gate);
        }
        var saved = _services.Benchmarks.ReadSaved(2);
        var snapshot = await _services.Benchmarks.CaptureAsync($"snapshot-{DateTime.Now:yyyyMMdd-HHmmss}", ct);
        var savedResult = _services.Benchmarks.Save(snapshot);
        if (saved.Count > 0)
        {
            var comparison = _services.Benchmarks.Compare(saved[^1], snapshot);
            ctx.Log(DiagnosticSeverity.Info, comparison.Summary);
            foreach (var delta in comparison.Deltas)
                ctx.Log(delta.Verdict == "unchanged" ? DiagnosticSeverity.Info : DiagnosticSeverity.Info,
                    $"{delta.Metric}: {delta.Before:0.##} → {delta.After:0.##} ({delta.Verdict})");
        }
        else
        {
            ctx.Log(DiagnosticSeverity.Info, "First snapshot recorded. Run it again later to see a comparison.");
        }
        return savedResult;
    });

    // The runbook service executes each step through the engine, so this action only orchestrates; it does not
    // perform any state change of its own.
    private Task RunSafeProfileAsync() => RunLocalActionAsync("Run safe profile", async (ctx, ct) =>
    {
        var profile = ProCliService.BuiltInProfile("safe");
        if (profile is null)
        {
            ctx.Find(DiagnosticSeverity.Error, "Profile missing", "The built-in 'safe' profile could not be resolved.");
            return ctx.Complete(OperationResultKind.Failed, "The built-in 'safe' profile could not be resolved.");
        }
        ctx.Log(DiagnosticSeverity.Info, "Running the safe profile: full check, safe cleanup, storage analysis.");
        var run = await _services.Runbooks.RunAsync(profile, "safe", _services.Logger, ct);
        foreach (var result in run.Results) _lastCompletedResult = result;
        ctx.Log(run.FailedSteps > 0 ? DiagnosticSeverity.Error : DiagnosticSeverity.Success, run.Summary);
        return ctx.Complete(run.Kind, run.Summary, reclaimedBytes: run.TotalReclaimedBytes);
    });

    private Task ListSchedulesAsync() => RunLocalActionAsync("Scheduled maintenance", async (ctx, ct) =>
    {
        var result = await _services.Scheduler.ListAsync(ct);
        foreach (var finding in result.Findings) ctx.Find(finding.Severity, finding.Title, finding.Detail, finding.Recommendation);
        if (result.Kind == OperationResultKind.UserActionRequired)
            ctx.Find(DiagnosticSeverity.Warning, "Pro feature", result.Summary, "Install a license key to unlock scheduled maintenance.");
        return result;
    });

    private Task RegisterCustomTargetAsync() => RunLocalActionAsync("Register custom cleanup target", async (ctx, ct) =>
    {
        var path = System.Windows.Clipboard.ContainsText()
            ? System.Windows.Clipboard.GetText().Trim()
            : string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            ctx.Find(DiagnosticSeverity.Warning, "No path on the clipboard",
                "Copy the full path of a cache folder you own to the clipboard, then run this again.",
                "Documents, the desktop, downloads, program files and Windows are always refused.");
            return ctx.Complete(OperationResultKind.UserActionRequired, "No path was found on the clipboard.");
        }
        return _services.CustomCleanup.Register(path, Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
    });

    /// <summary>Produces a read-only result to render a report from, used when no operation has run yet.</summary>
    private async Task<OperationResult> RunQuietFullCheckAsync(OperationContext ctx, CancellationToken ct) =>
        await _services.Maintenance.FullCheckAsync(ctx, ct);
    public void LaunchAdvancedTool(string name) { try { _services.AdvancedTools.Launch(name); } catch (Exception ex) { _services.Logger.Error("Advanced tool launch failed", ex, new { name }); _dialogs.Error($"Could not launch {name}.\n\n{ex.Message}", "WinTune"); } }
    private Task OpenReportsAsync() { TryOpenFolder(_services.Reports.OpenReportsFolder, "reports"); return Task.CompletedTask; }
    private Task OpenDataAsync() { TryOpenFolder(() => _services.Reports.OpenDataFolder(_services.Paths.Root), "application data"); return Task.CompletedTask; }

    private void TryOpenFolder(Action open, string what)
    {
        try { open(); }
        catch (Exception ex)
        {
            _services.Logger.Error($"Could not open {what} folder", ex);
            _dialogs.Warn($"WinTune could not open the {what} folder.\n\n{ex.Message}", "WinTune");
        }
    }

    private Task AboutAsync()
    {
        _dialogs.Inform(
            $"WinTune {VersionLabel}\n\n"
            + "Native Windows diagnostics, maintenance and repair center.\n\n"
            + "Core operation needs no cloud service and no account. WinTune collects no telemetry.\n"
            + $"Local data: {_services.Paths.Root}\n\n"
            + "Edition keys are verified locally and are tamper-resistant, not tamper-proof. "
            + "Report bundles are tamper-evident; they are not third-party signed certificates.",
            "About WinTune");
        return Task.CompletedTask;
    }
    private Task CancelAsync() { try { _operationCts?.Cancel(); OperationStatus = "Cancellation requested…"; } catch (ObjectDisposedException) { } catch (InvalidOperationException) { } return Task.CompletedTask; }
    private void RaiseAllCommands()
    {
        if (_allCommands is null) return;
        foreach (var command in _allCommands)
        {
            switch (command)
            {
                case AsyncRelayCommand async: async.RaiseCanExecuteChanged(); break;
                case RelayCommand relay: relay.RaiseCanExecuteChanged(); break;
            }
        }
    }
    /// <summary>
    /// States how many Windows administrator (UAC) approvals an operation will ask for.
    /// </summary>
    /// <remarks>
    /// Windows cannot batch UAC approvals across processes, so the count is a direct consequence of how many
    /// elevated commands an operation issues. WinTune batches each operation into as few elevated commands as
    /// it can, and then says the remaining number out loud, so the prompts are expected rather than alarming.
    /// </remarks>
    internal static string Approvals(int count, string message) => count switch
    {
        0 => $"{message}{Environment.NewLine}{Environment.NewLine}No administrator approval is needed for this operation.",
        1 => $"{message}{Environment.NewLine}{Environment.NewLine}This operation needs 1 administrator approval (one UAC prompt).",
        _ => $"{message}{Environment.NewLine}{Environment.NewLine}This operation needs {count} administrator approvals (UAC prompts), because Windows requires each step to be approved separately."
    };

    private bool Confirm(string message, string caption) =>
        // Default No is enforced by the dialog service. A confirmation whose Enter key accepts a cleanup is a
        // trap, not a confirmation.
        _dialogs.Confirm(message, caption, destructive: true);
    private static string FormatUptime(TimeSpan v) => v.TotalDays >= 1 ? $"{(int)v.TotalDays}d {v.Hours}h" : $"{v.Hours}h {v.Minutes}m";
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null) { if (EqualityComparer<T>.Default.Equals(field,value)) return false; field = value; Raise(name); return true; }
    private void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
