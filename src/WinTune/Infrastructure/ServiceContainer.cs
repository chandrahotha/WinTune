using WinTune.Data;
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
    public EvidenceService Evidence { get; }
    public EvidenceExplainService EvidenceExplain { get; }
    public Database Database { get; }
    public Repository Repository { get; }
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
    public AppInventoryService AppInventory { get; }
    public UpdateScanService UpdateScan { get; }
    public AppUninstallService AppUninstall { get; }
    public AppSelectionService AppSelection { get; }
    public AppPreviewService AppPreviews { get; }
    public MaintenancePolicyService MaintenancePolicy { get; }
    public AnalyticsService Analytics { get; }
    public RecoveryService Recovery { get; }
    public PackageTrustService Packages { get; }
    public SignedRunbookRunner SignedRunbooks { get; }
    public MachineProfileService Machines { get; }
    public FleetAggregationService Fleet { get; }
    public ReportingCertificateService Reporting { get; }
    public ExecutionApprovalService Approvals { get; }
    public OperationGovernanceService Governance { get; }
    public SupportBundleService Bundles { get; }
    public IncidentService Incidents { get; }
    public BatchPlannerService Batch { get; }
    public LifecycleIndicatorService Lifecycle { get; }
    public BrowserPrivacyService BrowserPrivacy { get; }
    public DataPostureService DataPosture { get; }
    public RebootCoordinator Reboots { get; }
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
    public SettingsService Settings { get; }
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
        // Settings load before anything that consults them: the reports directory and the elevated capture
        // transport are both chosen by preference, and a service built before the load would silently take the
        // default for one run.
        Settings = new SettingsService(Paths.Root, Logger);
        Settings.Load();
        var reportsDirectory = string.IsNullOrWhiteSpace(Settings.Current.ReportsDirectory)
            ? Paths.ReportsDirectory
            : Settings.Current.ReportsDirectory;
        ProcessRunner = new ProcessRunner(Logger) { UsePipeCapture = Settings.Current.UsePipeCapture };
        // Followed rather than read once, so the transport a later elevated launch uses is the one the
        // settings surface says is in force. An elevated process already running keeps what it started with.
        Settings.PipeCaptureChanged += usePipe => ProcessRunner.UsePipeCapture = usePipe;
        PowerShell = new PowerShellRunner(ProcessRunner);
        Safety = new SafetyService(Logger, PowerShell);
        DuplicateFileService duplicates = new();
        Duplicates = duplicates;
        SystemHealth = new SystemHealthService(Logger);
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
        Database = Database.Open(System.IO.Path.Combine(Paths.Root, "wintune.db"));
        Repository = new Repository(Database);
        History = new HistoryService(Paths.Root, Logger, Repository);
        Reports = new ReportService(Logger, reportsDirectory, History, Narratives);

        // The evidence corpus is built from documentation compiled into this build, so it is available offline
        // and cannot be edited on disk between runs.
        Evidence = new EvidenceService(Database, Logger);
        var corpus = EvidenceCorpus.Bootstrap(Evidence);
        EvidenceExplain = new EvidenceExplainService(Evidence, Logger, reportsDirectory);

        if (!corpus.IsComplete)
        {
            // Logged rather than thrown. A corpus that did not fully load means the product will answer UNKNOWN
            // about its own behaviour; that is degraded, not broken, and refusing to start over it would be a
            // worse outcome than a visible warning.
            Logger.Warn("Evidence corpus did not load completely", new
            {
                missing = corpus.Missing,
                documents = corpus.Documents,
                chunks = corpus.Chunks
            });
        }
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
        AppInventory = new AppInventoryService(PowerShell, Logger);
        UpdateScan = new UpdateScanService(PowerShell, Logger, AppInventory);
        AppUninstall = new AppUninstallService(AppInventory, Logger);
        AppSelection = new AppSelectionService(Paths.Root, Logger);
        MaintenancePolicy = new MaintenancePolicyService(Paths.Root, Logger);
        Reboots = new RebootCoordinator(Paths.Root, Logger);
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
        AppPreviews = new AppPreviewService(AppUninstall, AppInventory, AppSelection);
        AppPreviews.RegisterAll(Contracts);
        Preconditions = new PreconditionService(this, Logger);
        Preconditions.RegisterAll(Contracts);
        // The approval and governance services must exist before the engine that enforces them. Passing them as
        // EngineApprovals/EngineGovernance locals keeps the ordering explicit and makes it impossible to reorder
        // the field initialisations later without the engine silently receiving nulls and enforcing nothing.
        var engineApprovals = new ExecutionApprovalService(Paths.Root, Logger);
        var engineGovernance = new OperationGovernanceService(Paths.Root, Logger);
        engineGovernance.Load(new OperationContext("governance", Logger));

        Engine = new OperationEngine(Catalog, Logger, engineApprovals, engineGovernance);
        Approvals = engineApprovals;
        Governance = engineGovernance;
        Escalation = new RepairEscalationService(Logger);
        Verification = new VerifyService(this, Logger);
        Verification.RegisterAll(Contracts);
        // Composed before the report service, because the report service now composes the five-question
        // narrative itself rather than leaving a caller to remember to.
        Narratives = new ReportNarrativeService(Logger);
        Runbooks = new RunbookService(Catalog, Licensing, Engine, Logger,
            ConditionEvaluator.ForMachine(MaintenancePolicy.Read().Policy, PowerShell), Reboots);
        Cli = new ProCliService(Catalog, Runbooks, Licensing, this, Engine, Logger);
        Scheduler = new ScheduleService(ProcessRunner, Licensing, Logger);
        PdfReports = new PdfReportService(reportsDirectory, Logger);
        Benchmarks = new BenchmarkService(Path.Combine(Paths.Root, "benchmarks"), PowerShell, Logger);
        // After Benchmarks and History, because it reads both.
        Analytics = new AnalyticsService(Benchmarks, History, Logger);
        Recovery = new RecoveryService(PowerShell, Paths.Root, Logger);
// Approvals and governance already exist by now; they were created before the engine.
        Packages = new PackageTrustService(Paths.Root, Logger);
        SignedRunbooks = new SignedRunbookRunner(Packages, Runbooks, Catalog, Logger);
        Machines = new MachineProfileService(Paths.Root, Logger);
        Fleet = new FleetAggregationService(Logger);
        Reporting = new ReportingCertificateService(Paths.Root, Logger, History);
        Bundles = new SupportBundleService(Paths.Root, Paths.LogFile, Logger, History);
        Incidents = new IncidentService(Paths.Root, Logger);
        Batch = new BatchPlannerService();
        Lifecycle = new LifecycleIndicatorService(PowerShell, History);
        BrowserPrivacy = new BrowserPrivacyService(Logger);
        DataPosture = new DataPostureService(Logger);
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
                (ctx, ct) => Gated(ctx, services.Licensing, "custom-cleanup", c => services.CustomCleanup.CleanAsync(c, ct)),
                OperationRisk.Destructive, EscalationLevel.NonDestructiveRepair, RebootRequirement.None, RollbackSupport.None,
                "Deletes files under user-registered custom cleanup targets after the preview has enumerated them. Targets are limited to approved cache locations, and deletion cannot be undone."),
            new CatalogOperation("custom-cleanup-analyze", "Analyze registered custom targets", "Cleanup", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "custom-cleanup-analyze", c => services.CustomCleanup.EstimateAsync(c, ct))),
            new CatalogOperation("history-export-csv", "Export operation history as CSV", "Reporting", ProTier.Pro, false, false,
                (ctx, ct) => Gated(ctx, services.Licensing, "history-export-csv", _ => Task.FromResult(services.HistoryExport.ExportCsv())),
                OperationRisk.Safe,
                Description: "Writes every recorded operation run to history-export.csv in the reports directory. It creates a file and changes no system state."),
            new CatalogOperation("history-export-json", "Export operation history as JSON", "Reporting", ProTier.Pro, false, false,
                (ctx, ct) => Gated(ctx, services.Licensing, "history-export-json", _ => Task.FromResult(services.HistoryExport.ExportJson())),
                OperationRisk.Safe,
                Description: "Writes every recorded operation run to history-export.json in the reports directory, in the shape a later import can read back. It creates a file and changes no system state."),

            // The evidence engine. Neither can run an operation or choose one, which is the whole point - an
            // explanation is not authority. The corpus report writes nothing; the explain operation writes a
            // report into the application's own reports directory, which is rebuildable, so it is classified Safe
            // rather than ReadOnly. Calling it ReadOnly would make --describe claim it "only reads state" while it
            // creates a file.
            new CatalogOperation("evidence-explain", "Answer a question from the local documentation corpus, with citations", "Reporting", ProTier.Pro, false, false,
                (ctx, ct) => Gated(ctx, services.Licensing, "evidence-explain", c => services.EvidenceExplain.Ask(c, ct)),
                OperationRisk.Safe,
                Description: "Answers a question only when a passage of the local documentation corpus accounts for the question's terms, and refuses with the terms it could not account for otherwise. Writes the answer into the reports directory; runs no operation and changes no setting."),
            new CatalogOperation("evidence-corpus-report", "Report the evidence corpus and verify its integrity", "Reporting", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "evidence-corpus-report", c => services.EvidenceExplain.CorpusReport(c, ct))),
            new CatalogOperation("benchmark-capture", "Capture a performance snapshot", "Reporting", ProTier.Pro, false, false,
                (ctx, ct) => Gated(ctx, services.Licensing, "benchmark-capture", async c =>
                {
                    var snapshot = await services.Benchmarks.CaptureAsync($"run-{c.Id}", ct);
                    return services.Benchmarks.Save(snapshot);
                }),
                OperationRisk.Safe,
                Description: "Records one performance snapshot into the local benchmark store under the application data root. It reads system counters and writes a file; it changes no setting and runs no repair."),
            new CatalogOperation("baseline-capture", "Record a snapshot and assess it against this machine's baseline", "Reporting", ProTier.Pro, false, false,
                (ctx, ct) => Gated(ctx, services.Licensing, "baseline-capture", c => services.Baselines.CaptureAndAssessAsync(c, ct)),
                OperationRisk.Safe,
                Description: "Captures a performance snapshot and compares it with this machine's recorded baseline. It reads counters and writes a snapshot file; it changes no setting and runs no repair."),
            new CatalogOperation("baseline-assess", "Assess the current state against this machine's baseline", "Reporting", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "baseline-assess", c => services.Baselines.AssessAsync(c, ct))),
            new CatalogOperation("baseline-export", "Export the performance baseline as JSON", "Reporting", ProTier.Pro, false, false,
                (ctx, ct) => Gated(ctx, services.Licensing, "baseline-export", c =>
                {
                    var report = BaselineService.Analyze(services.Benchmarks.ReadSaved(200));
                    return Task.FromResult(services.Baselines.Export(report, Path.Combine(services.Paths.ReportsDirectory, "baselines")));
                }),
                OperationRisk.Safe,
                Description: "Writes the recorded baseline assessment to the baselines folder inside the reports directory, ready to be carried to another machine. It creates a file and changes no system state."),

            // Application lifecycle. The three read-only operations are Pro because enumerating every installed
            // program, every MSIX package and every portable executable is a fleet-inventory capability, not a
            // maintenance one. The uninstall operation is Destructive and therefore previewed.
            new CatalogOperation("app-inventory", "Installed program inventory", "Applications", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "app-inventory", c => services.AppInventory.DiagnoseAsync(c, ct))),
            new CatalogOperation("app-removal-list", "Show the programs nominated for removal", "Applications", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "app-removal-list", c => Task.FromResult(ListRemovals(services, c)))),
            new CatalogOperation("app-update-scan", "Outdated application scan", "Applications", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "app-update-scan", c => services.UpdateScan.DiagnoseAsync(c, ct))),
            new CatalogOperation("app-uninstall-plan", "Plan an uninstall and show its leftovers", "Applications", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "app-uninstall-plan", async c =>
                    await PlanUninstallAsync(services, c, ct))),
            new CatalogOperation("app-uninstall", "Uninstall the selected programs", "Applications", ProTier.Pro, true, false,
                (ctx, ct) => Gated(ctx, services.Licensing, "app-uninstall", c => UninstallAsync(services, c, ct)),
                OperationRisk.Destructive, EscalationLevel.TargetedRepair, RebootRequirement.Possible, RollbackSupport.None,
                "Runs each selected program's validated registered uninstall command. Uninstalling is not reversible: Windows offers no way to restore the files and settings it removes, so this declares no rollback support. Some installers report success with a pending restart."),

            // Automation. All read-only or policy-editing; none of them can change the machine by itself.
            new CatalogOperation("maintenance-policy-show", "Show the maintenance window policy", "Automation", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "maintenance-policy-show", c => Task.FromResult(ShowPolicy(services, c)))),
            new CatalogOperation("maintenance-policy-set", "Set the maintenance windows", "Automation", ProTier.Pro, false, false,
                (ctx, ct) => Gated(ctx, services.Licensing, "maintenance-policy-set", c => Task.FromResult(SetPolicy(services, c))),
                OperationRisk.Safe,
                Description: "Applies the maintenance windows declared in maintenance-policy.json and turns enforcement on. It writes only that policy file; when a declared window is malformed the policy is refused and left as it was."),
            new CatalogOperation("reboot-status", "Pending restart and deferred work", "Automation", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "reboot-status", c => services.Reboots.DiagnoseAsync(c, ct))),
            new CatalogOperation("deferred-work-clear", "Discard the deferred run record", "Automation", ProTier.Pro, false, false,
                (ctx, ct) => Gated(ctx, services.Licensing, "deferred-work-clear", c => Task.FromResult(ClearDeferred(services, c))),
                OperationRisk.Safe,
                Description: "Deletes resume-journal.json, the record of runbook steps deferred because a restart was pending. Nothing is run and no system state changes; the deferred steps are simply no longer resumed."),

            // Analytics. Read-only, built on snapshots and history already collected, so running it costs nothing.
            new CatalogOperation("analytics-trends", "Metric trends, recurring faults and storage growth", "Reporting", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "analytics-trends", c => services.Analytics.DiagnoseAsync(c, ct))),

            // Privacy. Read-only by construction: the service that looks at browser and local data has no
            // deletion path in it at all, which is how "never deletes passwords, cookies or history" is kept
            // rather than merely documented.
            new CatalogOperation("browser-privacy", "Browser extensions and private data classification", "Privacy", ProTier.Pro, false, true,
                (ctx, ct) => Gated(ctx, services.Licensing, "browser-privacy", c => services.BrowserPrivacy.DiagnoseAsync(c, ct))),
new CatalogOperation("data-posture", "Windows diagnostic-data and local data inventory", "Privacy", ProTier.Pro, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "data-posture", c => services.DataPosture.DiagnoseAsync(c, ct))),

              // Recovery. Reports what would let this machine be recovered today, and records what a repair did.
              // It never changes recovery configuration: re-enabling the recovery agent or switching on System
              // Restore are decisions for whoever administers the machine, not side effects of a maintenance run.
              new CatalogOperation("recovery-readiness", "Whether this machine could be recovered today", "Recovery", ProTier.Pro, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "recovery-readiness", c => services.Recovery.DiagnoseReadinessAsync(c, ct))),
              new CatalogOperation("repair-dependencies", "Ordering constraints between destructive operations", "Recovery", ProTier.Pro, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "repair-dependencies", c => services.Recovery.DiagnoseChainAsync(c, ct))),
              new CatalogOperation("repair-journal", "What previous repairs changed, and what can be reversed", "Recovery", ProTier.Pro, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "repair-journal", c => services.Recovery.DiagnoseJournalAsync(c, ct))),

              // Signed packages. Asymmetric (ECDSA P-256) rather than the shared secret used for edition keys:
              // a runbook from a colleague has to be verifiable by someone who does not hold our secret.
              // Both are read-only. Adding trust or revoking a publisher is state-changing and is exposed through
              // the service rather than the catalog, because it needs arguments the catalog signature does not carry.
              new CatalogOperation("package-verify", "Verify signed operation packages against the local trust store", "Security", ProTier.Technician, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "package-verify", c => services.Packages.VerifyAllAsync(c, ct))),
              new CatalogOperation("publisher-list", "Publishers this machine trusts, and any revocations", "Security", ProTier.Technician, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "publisher-list", c => services.Packages.ListPublishersAsync(c, ct))),
              new CatalogOperation("signed-runbook-list", "Signed runbooks that would be admitted, without running any", "Security", ProTier.Technician, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "signed-runbook-list", c => services.SignedRunbooks.ListAdmissibleAsync(c, ct))),

              // Technician inventory. Machines and templates are local files under the app data root and can be
              // copied between machines, so this keeps working with no account, no sync and no network.
              new CatalogOperation("machine-inventory", "Labelled machines and reusable maintenance templates", "Technician", ProTier.Technician, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "machine-inventory", c => services.Machines.InventoryAsync(c, ct))),

              // Fleet. Reads exported snapshots from a fixed local directory. No server, no sync, no account - a
              // technician carries the files between machines however they already do, which is the same offline
              // promise the rest of the product makes.
              new CatalogOperation("fleet-aggregate", "Aggregate exported snapshots from several machines", "Technician", ProTier.Technician, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "fleet-aggregate", c => services.Fleet.AggregateAsync(c, services.Machines.ProfilesFolder, ct))),
              new CatalogOperation("fleet-compare", "Group exported snapshots by identical operation set", "Technician", ProTier.Technician, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "fleet-compare", c => services.Fleet.GroupAsync(c, services.Machines.ProfilesFolder, ct))),
              new CatalogOperation("remediation-certificate", "What a handover certificate would record, from real history", "Reporting", ProTier.Technician, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "remediation-certificate", c => services.Reporting.DiagnoseCertificateReadinessAsync(c, ct))),

              // Governance and approval. Both read-only catalog operations: changing either is a state change that
              // needs arguments the catalog signature does not carry, so they remain service methods for now.
              new CatalogOperation("operation-governance", "Approved operations and organization exclusions", "Security", ProTier.Technician, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "operation-governance", c => services.Governance.ReportAsync(c, services.Catalog, ct))),
              new CatalogOperation("approval-policy", "Second-approval requirements, identity and outstanding approvals", "Security", ProTier.Technician, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "approval-policy", c => services.Approvals.ReportAsync(c, ct))),

              // Support bundle. Assembled from an explicit allowlist, never by copying the data folder, and the
              // manifest lists what was skipped as well as what was collected.
              new CatalogOperation("support-bundle-inventory", "What a support bundle would contain, without collecting it", "Diagnostics", ProTier.Technician, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "support-bundle-inventory", c => services.Bundles.InventoryAsync(c, ct))),

              // Checklists and incidents. Items name catalog operations only, so a checklist can be shared between
              // machines and checked against governance rather than becoming a place to hide a command.
              new CatalogOperation("checklist-inventory", "Maintenance checklists and recorded incidents", "Technician", ProTier.Technician, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "checklist-inventory", c => services.Incidents.ReportAsync(c, ct))),

              // Parallel planning. A pure function of operation ids - it starts nothing, so the decision can be
              // shown and challenged before any machine is touched.
              new CatalogOperation("batch-plan", "Which operations can safely run at the same time, and why not", "Technician", ProTier.Technician, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "batch-plan", c => services.Batch.ReportAsync(c, services.Catalog, ct))),
              new CatalogOperation("machine-selection", "Filter recorded machine labels, without contacting anything", "Technician", ProTier.Technician, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "machine-selection", c => services.Batch.ReportFilterAsync(c, services.Machines, null, ct))),

              // Lifecycle. Reports indicators with their evidence and never a lifespan estimate - see the service
              // remarks, which are the reason this operation is worded the way it is.
              new CatalogOperation("hardware-lifecycle", "Battery, disk and startup health indicators with their evidence", "Diagnostics", ProTier.Technician, false, true,
                  (ctx, ct) => Gated(ctx, services.Licensing, "hardware-lifecycle", c => services.Lifecycle.DiagnoseAsync(c, ct)))
        ];
    }

    /// <summary>Reports the stored maintenance policy without changing it.</summary>
    private static OperationResult ShowPolicy(ServiceContainer services, OperationContext ctx)
    {
        var (policy, readFailed) = services.MaintenancePolicy.Read();
        if (readFailed)
        {
            ctx.Find(DiagnosticSeverity.Error, "The maintenance policy could not be read",
                "The stored policy is unreadable, so WinTune has fallen back to refusing unattended maintenance rather than permitting it.",
                "Delete maintenance-policy.json under %LOCALAPPDATA%\\WinTune, then set the policy again.");
            return ctx.Complete(OperationResultKind.Failed, "The maintenance policy could not be read; unattended maintenance is blocked.");
        }

        ctx.Log(DiagnosticSeverity.Info, policy.Summary);
        foreach (var window in policy.Windows)
            ctx.Log(DiagnosticSeverity.Info, $"  {window.Label}");

        var open = policy.IsOpen(DateTimeOffset.Now);
        ctx.Log(DiagnosticSeverity.Info, open ? "Maintenance may run now." : "Maintenance is outside its window.");
        if (policy.Enforced && policy.Windows.Count == 0)
        {
            ctx.Find(DiagnosticSeverity.Warning, "Maintenance is enforced but no windows are configured",
                "With windows enforced and none configured, no step gated on a maintenance window will ever run.",
                "Add at least one window, or turn enforcement off.");
        }

        return ctx.Complete(OperationResultKind.Information, policy.Summary);
    }

    /// <summary>
    /// Applies the operator-declared maintenance windows, refusing anything that does not validate.
    /// </summary>
    private static OperationResult SetPolicy(ServiceContainer services, OperationContext ctx)
    {
        var service = services.MaintenancePolicy;
        var (declared, requiresAcPower, problem) = service.ReadDeclaredWindows();

        if (problem is not null)
        {
            ctx.Find(DiagnosticSeverity.Error, "The maintenance policy was not changed",
                problem,
                $"The policy is left as it was. Declare the windows in {service.WindowsFile} as day-of-week (0=Sunday) with start and end times.");
            return ctx.Complete(OperationResultKind.Failed, "The maintenance policy was not changed.");
        }

        var result = service.Save(enforced: true, requiresAcPower,
            declared.Select(w => (w.DayOfWeek, w.Start, w.End)).ToList());

        ctx.Log(DiagnosticSeverity.Info, result.Summary);
        foreach (var finding in result.Findings)
            ctx.Find(finding.Severity, finding.Title, finding.Detail, finding.Recommendation);
        return result;
    }

    /// <summary>Discards deferred work without running it.</summary>
    private static OperationResult ClearDeferred(ServiceContainer services, OperationContext ctx)
    {
        var (journal, readFailed) = services.Reboots.Peek();
        if (readFailed)
        {
            ctx.Find(DiagnosticSeverity.Error, "The deferred work record could not be read",
                "WinTune cannot tell what was waiting, so nothing was discarded.",
                "Delete resume-journal.json under %LOCALAPPDATA%\\WinTune.");
            return ctx.Complete(OperationResultKind.Failed, "The deferred work record could not be read.");
        }

        services.Reboots.Clear();
        var summary = journal is null
            ? "No deferred work was recorded."
            : $"Discarded the deferred record: {journal.Summary} Nothing was run.";
        ctx.Log(DiagnosticSeverity.Info, summary);
        return ctx.Complete(OperationResultKind.Completed, summary);
    }
    public static ServiceContainer Create(string? customRoot = null) => new(customRoot);

    /// <summary>Reports the current removal list without changing anything.</summary>
    private static OperationResult ListRemovals(ServiceContainer services, OperationContext ctx)
    {
        var (selections, readFailed) = services.AppSelection.Read();
        if (readFailed)
        {
            ctx.Find(DiagnosticSeverity.Error, "The removal list could not be read",
                "The saved selection of programs to remove is unreadable.",
                "Delete or repair app-removals.json under %LOCALAPPDATA%\\WinTune.");
            return ctx.Complete(OperationResultKind.Failed, "The removal list could not be read.");
        }

        if (selections.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Info, "No programs are nominated for removal.");
            return ctx.Complete(OperationResultKind.Information, "No programs are nominated for removal.");
        }

        foreach (var selection in selections)
            ctx.Log(DiagnosticSeverity.Info, $"{selection.Name} (nominated {selection.AddedUtc.ToLocalTime():yyyy-MM-dd HH:mm})");

        return ctx.Complete(OperationResultKind.Information,
            $"{selections.Count} program(s) nominated for removal. Nothing has been uninstalled; run the uninstall plan to review it.");
    }

    /// <summary>
    /// Reports what uninstalling the nominated programs would do, and does nothing.
    /// </summary>
    /// <remarks>
    /// This is the read-only half of the uninstall pair and shares the selection with it, so the preview the
    /// user approves and the operation that runs are built from the same list by the same code.
    /// </remarks>
    private static async Task<OperationResult> PlanUninstallAsync(
        ServiceContainer services,
        OperationContext ctx,
        CancellationToken ct)
    {
        var (selections, readFailed) = services.AppSelection.Read();
        if (readFailed)
        {
            ctx.Find(DiagnosticSeverity.Error, "The removal list could not be read",
                "The saved selection of programs to remove is unreadable.",
                "Delete or repair app-removals.json under %LOCALAPPDATA%\\WinTune, then nominate the programs again.");
            return ctx.Complete(OperationResultKind.Failed, "The removal list could not be read.");
        }

        if (selections.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Info, "No programs are nominated for removal, so there is nothing to plan.");
            return ctx.Complete(OperationResultKind.Information, "No programs are nominated for removal.");
        }

        ctx.Step("Building the uninstall plan");
        var plan = await services.AppUninstall.PlanAsync(selections.Select(s => s.Name).ToList(), ct);
        ctx.Log(DiagnosticSeverity.Info, plan.Summary);

        foreach (var target in plan.Targets)
        {
            ctx.Log(DiagnosticSeverity.Info,
                $"{target.App.Name}: would run '{target.Command.Display}'"
                + (target.Command.RequiresElevation ? " (administrator approval)" : " (current rights)")
                + (target.LeftoverBytes > 0 ? $", leaving {CleanupService.FormatBytes(target.LeftoverBytes)} behind" : string.Empty));
        }
        foreach (var target in plan.NotRemovable)
        {
            ctx.Find(DiagnosticSeverity.Warning, $"Cannot be uninstalled automatically: {target.App.Name}",
                "No usable uninstall command is recorded for this program. WinTune will not guess at a removal method.",
                "Remove it through Windows Settings, or the program's own uninstaller.");
        }
        foreach (var path in plan.UnprotectedPaths.Distinct())
        {
            ctx.Log(DiagnosticSeverity.Info, $"Not counted as leftover data because it is outside the approved cleanup locations: {path}");
        }

        return ctx.Complete(plan.IsEmpty ? OperationResultKind.UserActionRequired : OperationResultKind.Information, plan.Summary);
    }

    /// <summary>
    /// Runs each selected program's own uninstall command.
    /// </summary>
    /// <remarks>
    /// One failure does not stop the rest. A batch uninstall that halts on the first error leaves the user
    /// with no record of what was actually removed, which is the least useful outcome for an operation that
    /// cannot be undone. Each command's result is recorded individually and the summary says how many succeeded,
    /// how many failed and which ones.
    /// <para>
    /// Leftover directories are <b>reported, never deleted</b>. Removing a program's own data directory is how
    /// an uninstall operation destroys something the user wanted to keep, and no uninstaller gives a reliable
    /// way to tell configuration from content. The plan shows what is left so the user can decide.
    /// </para>
    /// </remarks>
    private static async Task<OperationResult> UninstallAsync(
        ServiceContainer services,
        OperationContext ctx,
        CancellationToken ct)
    {
        var (selections, readFailed) = services.AppSelection.Read();
        if (readFailed)
        {
            ctx.Find(DiagnosticSeverity.Error, "The removal list could not be read",
                "The saved selection of programs to remove is unreadable, so WinTune does not know what was requested and will not proceed.",
                "Delete or repair app-removals.json under %LOCALAPPDATA%\\WinTune, then nominate the programs again.");
            return ctx.Complete(OperationResultKind.Failed, "The removal list could not be read.");
        }

        if (selections.Count == 0)
        {
            ctx.Find(DiagnosticSeverity.Warning, "No programs were nominated for removal",
                "The removal list is empty, so there is nothing to uninstall.",
                "Nominate programs with the 'Nominate a program for removal' operation, review the plan, then uninstall.");
            return ctx.Complete(OperationResultKind.UserActionRequired, "No programs were nominated for removal.");
        }

        var requested = selections.Select(s => s.Name).ToList();
        var plan = await services.AppUninstall.PlanAsync(requested, ct);
        if (plan.IsEmpty)
        {
            ctx.Find(DiagnosticSeverity.Warning, "Nothing could be uninstalled",
                plan.Summary,
                "Programs registered without an uninstall command cannot be removed by WinTune, and it will not guess at a removal method.");
            return ctx.Complete(OperationResultKind.UserActionRequired, plan.Summary);
        }

        ctx.Step("Uninstalling");
        var succeeded = new List<string>();
        var failed = new List<(string Name, string Reason)>();
        var needsUserAction = new List<string>();
        var rebootRequired = false;

        foreach (var target in plan.Targets)
        {
            ct.ThrowIfCancellationRequested();
            var command = target.Command;

            try
            {
                var result = command.Kind == UninstallCommandKind.PowerShell
                    ? await services.PowerShell.RunAsync(command.Arguments, false, ct, TimeSpan.FromMinutes(10))
                    : await services.ProcessRunner.RunAsync(command.FileName, command.Arguments, command.RequiresElevation, ct, TimeSpan.FromMinutes(10));

                // 3010 and 1641 mean the uninstall succeeded and Windows needs a restart. Reporting them as
                // failures would call a completed removal broken; reporting plain success would hide the restart.
                var requiresReboot = result.ExitCode is 3010 or 1641;
                if (result.Success || requiresReboot)
                {
                    rebootRequired |= requiresReboot;
                    succeeded.Add(target.App.Name);
                    ctx.Log(DiagnosticSeverity.Success,
                        $"{target.App.Name} uninstalled" + (command.RequiresElevation ? " with administrator approval." : ".")
                        + (requiresReboot ? " A restart is required to finish." : string.Empty));
                }
                else
                {
                    var reason = ExplainUninstallFailure(result);
                    failed.Add((target.App.Name, reason));
                    ctx.Find(DiagnosticSeverity.Error, $"Failed to uninstall {target.App.Name}", reason,
                        "The program's installer returned an error. It may require an interactive window, or may be running.");
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                failed.Add((target.App.Name, "Administrator approval was cancelled."));
                ctx.Find(DiagnosticSeverity.Warning, $"Administrator approval was cancelled for {target.App.Name}",
                    "Windows did not receive approval, so this uninstall did not run.",
                    "Run the uninstall again if you still want it removed.");
                break;
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 740)
            {
                needsUserAction.Add(target.App.Name);
                ctx.Find(DiagnosticSeverity.Warning, $"{target.App.Name} needs administrator rights",
                    "The registered uninstaller requires elevation. WinTune does not elevate vendor uninstall commands, because a registry value is not a trustworthy instruction to run with administrator rights.",
                    "Uninstall it from Windows Settings, or run its own uninstaller and approve the prompt yourself.");
            }
            catch (Exception ex)
            {
                failed.Add((target.App.Name, ex.Message));
                ctx.Find(DiagnosticSeverity.Error, $"Failed to uninstall {target.App.Name}",
                    $"{ex.GetType().Name}: {ex.Message}",
                    "The uninstaller could not be started. The program may be running, or its registered command may no longer exist.");
            }
        }

        foreach (var target in plan.Targets.Where(t => t.LeftoverBytes > 0))
        {
            ctx.Log(DiagnosticSeverity.Info,
                $"{CleanupService.FormatBytes(target.LeftoverBytes)} of data remains in: {string.Join(", ", target.LeftoverDirectories)}");
        }

        var kind = failed.Count == 0 && needsUserAction.Count == 0
            ? OperationResultKind.Completed
            : succeeded.Count > 0
                ? OperationResultKind.PartialSuccess
                : failed.Count == 0
                    ? OperationResultKind.UserActionRequired
                    : OperationResultKind.Failed;

        var parts = new List<string> { $"{succeeded.Count} program(s) uninstalled" };
        if (failed.Count > 0) parts.Add($"{failed.Count} failed: {string.Join(", ", failed.Select(f => f.Name))}");
        if (needsUserAction.Count > 0) parts.Add($"{needsUserAction.Count} need administrator rights: {string.Join(", ", needsUserAction)}");
        if (rebootRequired) parts.Add("a restart is required to finish");
        if (plan.TotalLeftoverBytes > 0 && succeeded.Count > 0)
            parts.Add($"{CleanupService.FormatBytes(plan.TotalLeftoverBytes)} of data was left behind");

        return ctx.Complete(kind, string.Join("; ", parts) + ".", rebootRequired: rebootRequired);
    }

    private static string ExplainUninstallFailure(ProcessResult result)
    {
        var meaning = result.ExitCode switch
        {
            1602 => "The user cancelled the installer.",
            1603 => "The installer reported a fatal error.",
            1618 => "Another installation is already in progress.",
            _ => string.Empty
        };

        var detail = result.StandardError.Trim();
        if (detail.Length == 0) detail = result.StandardOutput.Trim();
        if (detail.Length > 400) detail = detail[..400] + "…";

        return string.Join(" ",
            new[] { meaning, detail, meaning.Length == 0 && detail.Length == 0 ? $"The installer returned exit code {result.ExitCode}." : string.Empty }
                .Where(part => part.Length > 0));
    }
}
