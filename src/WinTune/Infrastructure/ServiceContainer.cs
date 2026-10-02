using WinTune.Services;

namespace WinTune.Infrastructure;

public sealed class ServiceContainer
{
    public AppDataPaths Paths { get; }
    public JsonlLogger Logger { get; }
    public ProcessRunner ProcessRunner { get; }
    public PowerShellRunner PowerShell { get; }
    public SafetyService Safety { get; }
    public SystemHealthService SystemHealth { get; }
    public CleanupService Cleanup { get; }
    public DuplicateFileService Duplicates { get; }
    public StorageService Storage { get; }
    public NetworkService Network { get; }
    public RepairService Repair { get; }
    public OptimizationService Optimization { get; }
    public DeveloperCleanupService Developer { get; }
    public DockerService Docker { get; }
    public DeviceService Devices { get; }
    public PeripheralRepairService Peripherals { get; }
    public StartupService Startup { get; }
    public PerformanceService Performance { get; }
    public BrowserCleanupService Browsers { get; }
    public PowerService Power { get; }
    public AdvancedToolsService AdvancedTools { get; }
    public HistoryService History { get; }
    public ReportService Reports { get; }
    public SecurityService Security { get; }
    public WindowsServiceHealthService WindowsServices { get; }
    public EventDiagnosticsService Events { get; }
    public MaintenanceService Maintenance { get; }
    public ProLicensingService Licensing { get; }
    public OperationCatalog Catalog { get; }
    public RunbookService Runbooks { get; }
    public ProCliService Cli { get; }

    private ServiceContainer(string? customRoot = null)
    {
        Paths = AppDataPaths.Create(customRoot);
        Logger = new JsonlLogger(Paths.LogFile);
        ProcessRunner = new ProcessRunner(Logger);
        PowerShell = new PowerShellRunner(ProcessRunner);
        Safety = new SafetyService(Logger, PowerShell);
        DuplicateFileService duplicates = new();
        Duplicates = duplicates;
        SystemHealth = new SystemHealthService(PowerShell, Logger);
        Cleanup = new CleanupService(Logger);
        Storage = new StorageService(PowerShell, Duplicates);
        Network = new NetworkService(Logger, ProcessRunner);
        Repair = new RepairService(Logger, ProcessRunner, PowerShell, Safety);
        Optimization = new OptimizationService(ProcessRunner);
        Developer = new DeveloperCleanupService(Logger);
        Docker = new DockerService(ProcessRunner);
        Devices = new DeviceService(Logger, PowerShell);
        Peripherals = new PeripheralRepairService(PowerShell, ProcessRunner);
        Startup = new StartupService(PowerShell);
        Performance = new PerformanceService(PowerShell);
        Browsers = new BrowserCleanupService(Logger);
        Power = new PowerService(ProcessRunner, PowerShell);
        AdvancedTools = new AdvancedToolsService(Logger);
        History = new HistoryService(Paths.Root, Logger);
        Reports = new ReportService(Logger, Paths.ReportsDirectory, History);
        Security = new SecurityService(PowerShell);
        WindowsServices = new WindowsServiceHealthService(PowerShell);
        Events = new EventDiagnosticsService(PowerShell);
        Maintenance = new MaintenanceService(SystemHealth, Cleanup, Storage, Network, Repair, Optimization, Developer, Docker, Devices, Startup, Browsers, Security, Events, Performance, Peripherals, Power, WindowsServices);
        Licensing = new ProLicensingService(Logger, Paths.Root);
        Catalog = OperationCatalog.Build(this);
        Runbooks = new RunbookService(Catalog, Licensing, Logger);
        Cli = new ProCliService(Catalog, Runbooks, Licensing, this, Logger);
    }
    public static ServiceContainer Create(string? customRoot = null) => new(customRoot);
}
