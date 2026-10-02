using WinTune.Models;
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
    public CrashDiagnosticsService Crashes { get; }
    public UpdateHealthService UpdateHealth { get; }
    public SecurityPostureService SecurityPosture { get; }
    public SystemInventoryService Inventory { get; }
    public StorageHealthService StorageHealth { get; }
    public NetworkConfigurationService NetworkConfiguration { get; }
    public PowerDiagnosticsService PowerDetails { get; }
    public StorageCapacityService StorageCapacity { get; }
    public SecurityEventService SecurityEvents { get; }
    public MaintenanceService Maintenance { get; }
    public SystemStatusService Status { get; }
    public OperationEngine Engine { get; }
    public PreviewService Previews { get; }
    public ProLicensingService Licensing { get; }
    public RepairEscalationService Escalation { get; }
    public VerifyService Verification { get; }
    public ReportNarrativeService Narratives { get; }
    public OperationCatalog Catalog { get; }
    public ContractRegistry Contracts { get; }
    public PreconditionService Preconditions { get; }
    public RunbookService Runbooks { get; }
    public ProCliService Cli { get; }
    public BaselineService Baselines { get; }
    public ScheduleService Scheduler { get; }
    public PdfReportService PdfReports { get; }
    public BenchmarkService Benchmarks { get; }
    public ReportSigningService Signing { get; }
    public HistoryExportService HistoryExport { get; }
    public CustomCleanupService CustomCleanup { get; }
    public AdvancedDedupService AdvancedDedup { get; }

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
        Crashes = new CrashDiagnosticsService(PowerShell, Logger);
        UpdateHealth = new UpdateHealthService(PowerShell, Logger);
        SecurityPosture = new SecurityPostureService(PowerShell, Logger);
        Inventory = new SystemInventoryService(PowerShell, Logger);
        StorageHealth = new StorageHealthService(PowerShell, Logger);
        NetworkConfiguration = new NetworkConfigurationService(PowerShell, Logger);
        PowerDetails = new PowerDiagnosticsService(PowerShell, Logger);
        StorageCapacity = new StorageCapacityService(Logger);
        SecurityEvents = new SecurityEventService(PowerShell, Logger);
        Maintenance = new MaintenanceService(SystemHealth, Cleanup, Storage, Network, Repair, Optimization, Developer, Docker, Devices, Startup, Browsers, Security, Events, Performance, Peripherals, Power, WindowsServices);
        Licensing = new ProLicensingService(Logger, Paths.Root);
        CustomCleanup = new CustomCleanupService(Paths.Root, Licensing, Logger);
        Status = new SystemStatusService(PowerShell, Logger);
        // The engine and the contract registry are composed before anything can run, so no operation can be
        // reached through a path that skipped the contract. The catalog is the aggregate root that owns the
        // registry, so previews and verifications registered after the catalog is built still resolve against
        // the same instance the catalog reports.
        Contracts = new ContractRegistry();
        Catalog = OperationCatalog.Build(this, Contracts).WithProOperations(BuildProOperations(this));
        Previews = new PreviewService(Cleanup, Browsers, Developer, Docker, CustomCleanup, PowerShell, Logger);
        Previews.RegisterAll(Contracts);
        Preconditions = new PreconditionService(this, Logger);
        Preconditions.RegisterAll(Contracts);
        Engine = new OperationEngine(Catalog, Logger);
        Escalation = new RepairEscalationService(Logger);
        Verification = new VerifyService(this, Logger);
        Verification.RegisterAll(Contracts);
        Narratives = new ReportNarrativeService(Logger);
        Runbooks = new RunbookService(Catalog, Licensing, Engine, Logger);
        Cli = new ProCliService(Catalog, Runbooks, Licensing, this, Engine, Logger);
        Scheduler = new ScheduleService(ProcessRunner, Licensing, Logger);
        PdfReports = new PdfReportService(Path.Combine(Paths.Root, "reports"), Logger);
        Benchmarks = new BenchmarkService(Path.Combine(Paths.Root, "benchmarks"), PowerShell, Logger);
        Baselines = new BaselineService(Benchmarks, Licensing, Logger);
        Signing = new ReportSigningService(Logger);
        HistoryExport = new HistoryExportService(History, Paths.ReportsDirectory, Logger);
        AdvancedDedup = new AdvancedDedupService(Storage, Licensing, Logger);
    }

    /// <summary>
    /// The paid operations, added to the catalog after the free registry. Every entry is a thin wrapper that
    /// checks the license first and then performs exactly what the corresponding service does, so a paid
    /// operation and its free equivalent cannot drift apart in behaviour.
    /// </summary>
    private static IReadOnlyList<CatalogOperation> BuildProOperations(ServiceContainer services)
    {
        static async Task<OperationResult> Gated(OperationContext ctx, ProLicensingService license, string operationName, Func<OperationContext, Task<OperationResult>> body)
        {
            if (!license.IsUnlocked(ProTier.Pro, out var message))
            {
                ctx.Find(DiagnosticSeverity.Warning, "License required", message, "Activate a Pro or Enterprise license to use this operation.");
                return ctx.Complete(OperationResultKind.UserActionRequired, message);
            }
            return await body(ctx);
        }

        return
        [
            new CatalogOperation("custom-cleanup", "Clean registered custom targets", "Cleanup", ProTier.Pro, false, false,
                (ctx, ct) => Gated(ctx, services.Licensing, "custom-cleanup", c => services.CustomCleanup.CleanAsync(c, ct))),
            new CatalogOperation("custom-cleanup-analyze", "Analyze registered custom targets", "Cleanup", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "custom-cleanup-analyze", c => services.CustomCleanup.EstimateAsync(c, ct))),
            new CatalogOperation("history-export-csv", "Export operation history as CSV", "Reporting", ProTier.Pro, false, false,
                (ctx, ct) => Gated(ctx, services.Licensing, "history-export-csv", _ => Task.FromResult(services.HistoryExport.ExportCsv()))),
            new CatalogOperation("history-export-json", "Export operation history as JSON", "Reporting", ProTier.Pro, false, false,
                (ctx, ct) => Gated(ctx, services.Licensing, "history-export-json", _ => Task.FromResult(services.HistoryExport.ExportJson()))),
            new CatalogOperation("benchmark-capture", "Capture a performance snapshot", "Reporting", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "benchmark-capture", async c =>
                {
                    var snapshot = await services.Benchmarks.CaptureAsync($"run-{c.Id}", ct);
                    return services.Benchmarks.Save(snapshot);
                })),
            new CatalogOperation("baseline-capture", "Record a snapshot and assess it against this machine's baseline", "Reporting", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "baseline-capture", c => services.Baselines.CaptureAndAssessAsync(c, ct))),
            new CatalogOperation("baseline-assess", "Assess the current state against this machine's baseline", "Reporting", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "baseline-assess", c => services.Baselines.AssessAsync(c, ct))),
            new CatalogOperation("baseline-export", "Export the performance baseline as JSON", "Reporting", ProTier.Pro, false, false,
                (ctx, ct) => Gated(ctx, services.Licensing, "baseline-export", c =>
                {
                    var report = BaselineService.Analyze(services.Benchmarks.ReadSaved(200));
                    return Task.FromResult(services.Baselines.Export(report, Path.Combine(services.Paths.ReportsDirectory, "baselines")));
                }))
        ];
    }
    public static ServiceContainer Create(string? customRoot = null) => new(customRoot);
}
