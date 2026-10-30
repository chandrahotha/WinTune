using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// One entry in the machine-readable operation registry that the CLI, runbooks, the batch queue and the
/// scheduler all resolve against.
/// </summary>
/// <param name="Id">Stable machine name, e.g. <c>full-check</c>. This is the name users script against, so it
/// must not change when the on-screen wording changes.</param>
/// <param name="MinimumTier">The cheapest edition that may run this operation. Community operations are never
/// gated: the sacred rules promise the base operations to every user forever.</param>
/// <param name="Execute">The service call. Every entry funnels through a real service method, so running an
/// operation headlessly executes exactly the code the cockpit runs, including its guardrails.</param>
public sealed record CatalogOperation(
    string Id,
    string DisplayName,
    string Category,
    ProTier MinimumTier,
    bool RequiresElevation,
    bool ReadOnly,
    Func<OperationContext, CancellationToken, Task<OperationResult>> Execute,
    OperationRisk Risk = OperationRisk.ReadOnly,
    EscalationLevel Escalation = EscalationLevel.Diagnose,
    RebootRequirement Reboot = RebootRequirement.None,
    RollbackSupport Rollback = RollbackSupport.NotApplicable,
    string Description = "")
{
    public bool IsFree => MinimumTier == ProTier.Community;

    /// <summary>
    /// Optional preview attached directly to the operation.
    /// </summary>
    /// <remarks>
    /// Set by the composition root through <see cref="PreviewService"/>, or by tests. Kept off the positional
    /// constructor because most operations are read-only and have nothing to preview; a required parameter
    /// would push <c>null</c> into every one of them and make the common case look like the exception.
    /// </remarks>
    public Func<OperationContext, CancellationToken, Task<OperationPreview>>? Preview { get; init; }

    /// <summary>Optional verification attached directly to the operation. See <see cref="Preview"/>.</summary>
    public Func<OperationContext, CancellationToken, Task<VerificationOutcome>>? Verify { get; init; }

    /// <summary>
    /// Conditions that must hold before this operation may start.
    /// </summary>
    /// <remarks>
    /// The engine checks these before the preview, and treats a check that throws as unmet rather than
    /// satisfied — guessing "fine" after a failed check is how a safety gate gets bypassed. Declaring them here
    /// rather than inside the service keeps them visible next to the risk they guard, so an operation classified
    /// destructive can be read in one place to see what it will refuse to do.
    /// </remarks>
    public IReadOnlyList<OperationPrecondition> Preconditions { get; init; } = [];

    /// <summary>
    /// The full contract for this operation, built from the metadata the catalog already holds.
    /// </summary>
    /// <remarks>
    /// Preview and verification are attached from the service's own registered hooks rather than being
    /// declared here, so a preview cannot drift from the cleanup code it describes. The catalog owns identity
    /// and risk; the service owns how the change is enumerated and confirmed.
    /// </remarks>
    /// <remarks>
    /// Preconditions default to those declared on the operation. The parameter exists for the rare case where a
    /// caller must add a condition for one specific run, such as a runbook author narrowing an operation.
    /// </remarks>
    public OperationContract ToContract(
        IReadOnlyList<OperationPrecondition>? preconditions = null) =>
        new()
        {
            Id = Id,
            DisplayName = DisplayName,
            Category = Category,
            Description = Description.Length > 0
                ? Description
                : $"{DisplayName} ({Category.ToLowerInvariant()} domain).",
            Risk = Risk,
            Privilege = RequiresElevation ? PrivilegeLevel.Administrator : PrivilegeLevel.Standard,
            Escalation = Escalation,
            Reboot = Reboot,
            Rollback = Rollback,
            MinimumTier = MinimumTier,
            Preview = Preview,
            Preconditions = preconditions ?? Preconditions,
            Verify = Verify,
            Execute = Execute
        };
}

/// <summary>
/// The single allowlist of operations that automation surfaces may invoke.
/// </summary>
/// <remarks>
/// This exists so that a runbook, a scheduled task or a CLI argument can never name something the application
/// does not already do. Names are matched against this registry only; there is no path from a user-supplied
/// string to reflection, PowerShell or a process launch. An unknown name is rejected rather than guessed at,
/// which is what stops a crafted profile from turning WinTune into a generic script runner.
/// </remarks>
public sealed class OperationCatalog
{
    private readonly Dictionary<string, CatalogOperation> _byId;

    /// <summary>
    /// The preview and verification implementations for this catalog's operations.
    /// </summary>
    /// <remarks>
    /// The catalog owns the registry so that a contract's preview can never be resolved from a different
    /// composition root than the operation it describes. Two catalogs in the same process — as the test suite
    /// creates — therefore cannot see each other's registrations.
    /// </remarks>
    public ContractRegistry Contracts { get; }

    private OperationCatalog(Dictionary<string, CatalogOperation> byId, ContractRegistry contracts)
    {
        _byId = byId;
        Contracts = contracts;
    }

    /// <summary>Builds a catalog from an explicit set. Used by tests to assert runbook and CLI behaviour
    /// without needing the full service container.</summary>
    internal static OperationCatalog ForTesting(IEnumerable<CatalogOperation> operations)
    {
        var map = new Dictionary<string, CatalogOperation>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in operations)
        {
            if (map.ContainsKey(entry.Id))
                throw new InvalidOperationException($"Duplicate operation id '{entry.Id}' in the catalog.");
            map[entry.Id] = entry;
        }
        // A test catalog gets its own empty registry. Registrations are therefore visible only to the catalog
        // that made them, so two catalogs in the same process cannot contaminate each other.
        return new OperationCatalog(map, new ContractRegistry());
    }

    public IReadOnlyCollection<CatalogOperation> All => _byId.Values;

    public IReadOnlyCollection<string> Ids => _byId.Keys;

    public bool TryGet(string? id, out CatalogOperation operation)
    {
        operation = null!;
        return !string.IsNullOrWhiteSpace(id) && _byId.TryGetValue(Normalize(id), out operation!);
    }

    /// <summary>Case- and separator-insensitive so <c>Full_Check</c> and <c>full-check</c> both resolve.</summary>
    internal static string Normalize(string id) => id.Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-');

    /// <summary>
    /// Operations the interface must not offer as a direct action.
    /// </summary>
    /// <remarks>
    /// A system reset is reachable, but only as a level on the repair ladder and only when a diagnosis justifies
    /// it. Exposing it as a button is what "never perform the strongest repair first" is written to prevent, so
    /// it is named here rather than left to a reviewer to notice.
    /// </remarks>
    internal static IReadOnlyCollection<string> EscalationOnlyOperations { get; } = ["reset-network"];

    /// <summary>True when the interface is allowed to invoke this operation directly.</summary>
    public bool IsDirectlyInvokable(CatalogOperation operation) =>
        !EscalationOnlyOperations.Contains(operation.Id, StringComparer.OrdinalIgnoreCase);

    public static OperationCatalog Build(ServiceContainer services, ContractRegistry contracts)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(contracts);
        var entries = new List<CatalogOperation>
        {
            new("full-check", "Full system check", "Diagnostic", ProTier.Community, false, true, services.Maintenance.FullCheckAsync),
            new("safe-maintenance", "Safe maintenance", "Cleanup", ProTier.Community, false, false, services.Maintenance.SafeMaintenanceAsync,
                OperationRisk.Safe, EscalationLevel.NonDestructiveRepair, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Runs the safe cache cleanup plus the read-only storage, developer and browser analyses. Removes only rebuildable cache content; user documents, passwords, cookies and Docker volumes are never targeted."),
            new("system-diagnose", "System health diagnostics", "Diagnostic", ProTier.Community, false, true, services.SystemHealth.DiagnoseAsync),
            new("performance-analyze", "Performance bottleneck analysis", "Diagnostic", ProTier.Community, false, true, services.Performance.AnalyzeAsync),
            new("device-diagnose", "Hardware and PnP diagnostics", "Diagnostic", ProTier.Community, false, true, services.Devices.DiagnoseAsync),
            new("storage-analyze", "Drive capacity analysis", "Storage", ProTier.Community, false, true, services.Storage.AnalyzeAsync),
            new("startup-analyze", "Startup program inventory", "System", ProTier.Community, false, true, services.Startup.AnalyzeAsync),
            new("security-diagnose", "Defender and firewall health", "System", ProTier.Community, false, true, services.Security.DiagnoseAsync),
            new("event-diagnostics", "Recent Windows error events", "Diagnostic", ProTier.Community, false, true, services.Events.DiagnoseRecentErrorsAsync),
            new("power-diagnose", "Battery and power health", "System", ProTier.Community, false, true, services.Power.DiagnoseAsync),
            new("windows-services", "Windows service health", "Diagnostic", ProTier.Community, false, true, services.WindowsServices.DiagnoseAsync),
            new("network-diagnose", "Network diagnostics", "Diagnostic", ProTier.Community, false, true, services.Network.DiagnoseAsync),
            new("peripherals-diagnose", "Audio, Bluetooth and printer health", "Diagnostic", ProTier.Community, false, true, services.Peripherals.DiagnoseAsync),
            new("developer-analyze", "Developer cache analysis", "Cleanup", ProTier.Community, false, true, services.Developer.AnalyzeAsync),
            new("docker-analyze", "Docker storage analysis", "Cleanup", ProTier.Community, false, true, services.Docker.AnalyzeAsync),
            new("browsers-analyze", "Browser cache analysis", "Cleanup", ProTier.Community, false, true, services.Browsers.AnalyzeAsync),
            new("battery-report", "Generate Windows battery report", "System", ProTier.Community, false, false, services.Power.CreateBatteryReportAsync,
                OperationRisk.Safe, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Writes a Windows battery report into WinTune's reports directory. It creates a file and changes no system setting."),
            new("crash-diagnostics", "Bug check and application crash history", "Diagnostic", ProTier.Community, false, true, services.Crashes.DiagnoseCrashesAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Reads kernel bug checks, application crashes and unexpected shutdowns. A kernel bug check is reported separately from an application crash, because they are different problems."),
            new("hardware-errors", "WHEA hardware error history", "Diagnostic", ProTier.Community, false, true, services.Crashes.DiagnoseHardwareErrorsAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Reads Windows hardware error events and groups repeats by component. Reports repeated fault evidence, never a failure prediction."),
            new("update-health", "Windows Update health", "Diagnostic", ProTier.Community, false, true, services.UpdateHealth.DiagnoseUpdateHealthAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Reports update service state, a pending reboot and recent update failures from local state only."),
            new("support-status", "Windows build support status", "Diagnostic", ProTier.Community, false, true, services.UpdateHealth.DiagnoseSupportStatusAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Compares this build against Microsoft's published lifecycle dates. A build not in the table is reported as unknown, never optimistically supported."),
            new("security-posture", "BitLocker, Secure Boot, TPM and UAC posture", "Diagnostic", ProTier.Community, false, true, services.SecurityPosture.DiagnoseAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Reports BitLocker, Secure Boot, TPM, Defender, firewall and UAC state, plus local administrator and guest accounts. A control that cannot be read is reported as unknown, never as healthy."),
            new("scheduled-tasks", "Scheduled task inventory and failures", "Diagnostic", ProTier.Community, false, true, services.Inventory.DiagnoseScheduledTasksAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Lists scheduled tasks and highlights those whose last run failed. Identifies Microsoft and third-party tasks; disables nothing."),
            new("service-inventory", "Windows service inventory", "Diagnostic", ProTier.Community, false, true, services.Inventory.DiagnoseServicesAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Lists services and highlights those set to start automatically that are not running, which is the group that actually explains a dependency failing."),
            new("storage-health", "Disk health and system storage footprint", "Diagnostic", ProTier.Community, false, true, services.StorageHealth.DiagnoseAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Reports disk health indicators and the space held by the hibernation file, page file, Windows.old, restore points, WSL data and virtual disks. Reports health indicators and trends, never a failure prediction, and removes nothing."),
            new("network-configuration", "Proxy and WinHTTP configuration", "Diagnostic", ProTier.Community, false, true, services.NetworkConfiguration.DiagnoseAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Reports proxy configuration from every source and whether WinHTTP agrees with Internet Options. Disagreement is the usual cause of 'the browser works but my application does not'. Changes nothing."),
            new("battery-history", "Battery charge and discharge history", "Diagnostic", ProTier.Community, false, true, services.PowerDetails.DiagnoseBatteryHistoryAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Reads the battery's recorded charge and discharge events and computes wear against design capacity. Wear is reported as wear, never as a prediction of remaining life."),
            new("sleep-configuration", "Sleep, hibernate and Fast Startup configuration", "Diagnostic", ProTier.Community, false, true, services.PowerDetails.DiagnoseSleepConfigurationAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Reports the standby and hibernate timeouts for AC and battery power, and whether Fast Startup is on. A timeout of zero means never, which is reported as such rather than as unconfigured."),
            new("thermal", "CPU thermal readings", "Diagnostic", ProTier.Community, false, true, services.PowerDetails.DiagnoseThermalAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Reports temperature sensors and raises an advisory finding at 85 C or above. Most desktop processors expose no sensor at all; that is reported as unavailable, never as a comfortable temperature."),
            new("defender-signatures", "Malware definition freshness", "Diagnostic", ProTier.Community, false, true, services.SecurityEvents.DiagnoseSignatureAgeAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Reports how old the Defender definitions are, separately from whether real-time protection is on. Protection can be enabled and still be running against a month-old definition set."),
            new("security-events", "Security-relevant event log findings", "Diagnostic", ProTier.Community, false, true, services.SecurityEvents.DiagnoseSecurityEventsAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Reports logon, account and audit-policy events grouped by category with the meaning of each stated. Reports counts and context, never a verdict about an intrusion."),
            new("storage-capacity", "Volume, folder size and free-space pressure", "Diagnostic", ProTier.Community, false, true, services.StorageCapacity.DiagnoseAsync,
                OperationRisk.ReadOnly, EscalationLevel.Diagnose, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Reports every volume's free space against documented low and critical thresholds, and measures the well-known large folders. Folder walks are bounded, and a size from a truncated walk is reported as a lower bound."),

            new("cleanup-safe", "Safe cache cleanup", "Cleanup", ProTier.Community, false, false, services.Cleanup.CleanSafeAsync,
                OperationRisk.Safe, EscalationLevel.NonDestructiveRepair, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Removes temporary and cache files from approved per-user locations. Windows rebuilds them."),
            new("cleanup-deep", "Deep component cleanup", "Cleanup", ProTier.Community, true, false, services.Cleanup.DeepCleanupAsync,
                OperationRisk.Destructive, EscalationLevel.RecoveryAssistedRepair, RebootRequirement.Possible, RollbackSupport.Limited,
                "Creates a restore point, cleans system-wide temp and update cache, then runs DISM component cleanup."),
            new("recycle-bin", "Empty Recycle Bin", "Cleanup", ProTier.Community, false, false, services.Cleanup.EmptyRecycleBinAsync,
                OperationRisk.Destructive, EscalationLevel.NonDestructiveRepair, RebootRequirement.None, RollbackSupport.None,
                "Permanently empties the Recycle Bin on every fixed drive. This cannot be undone."),
            new("browser-cleanup", "Browser cache cleanup", "Cleanup", ProTier.Community, false, false, services.Browsers.CleanCacheAsync,
                OperationRisk.Safe, EscalationLevel.NonDestructiveRepair, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Removes browser cache subdirectories only. Passwords, cookies, sessions, bookmarks and history are excluded."),
            new("developer-cleanup", "Developer cache cleanup", "Cleanup", ProTier.Community, false, false, services.Developer.CleanCachesAsync,
                OperationRisk.Safe, EscalationLevel.NonDestructiveRepair, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Removes package and build caches for common developer tools. Source and project folders are never targeted."),
            new("docker-prune", "Docker safe prune", "Cleanup", ProTier.Community, false, false, services.Docker.SafePruneAsync,
                OperationRisk.Destructive, EscalationLevel.TargetedRepair, RebootRequirement.None, RollbackSupport.Limited,
                "Removes stopped containers, unused networks, dangling images and build cache. Docker volumes are never touched."),

            new("repair-windows", "DISM and SFC component repair", "Repair", ProTier.Community, true, false, services.Repair.RepairWindowsAsync,
                OperationRisk.Critical, EscalationLevel.SystemReset, RebootRequirement.Possible, RollbackSupport.Limited,
                "Runs DISM /RestoreHealth then SFC /scannow. Rebuilt components are not individually reversible."),
            new("repair-windows-update", "Windows Update store repair", "Repair", ProTier.Community, true, false, services.Repair.RepairWindowsUpdateAsync,
                OperationRisk.Critical, EscalationLevel.RecoveryAssistedRepair, RebootRequirement.Possible, RollbackSupport.Supported,
                "Stops update services and rebuilds the SoftwareDistribution store. The previous store is kept for rollback until verified."),
            new("repair-network", "DNS and DHCP internet repair", "Repair", ProTier.Community, true, false, services.Network.RepairAsync,
                OperationRisk.Safe, EscalationLevel.NonDestructiveRepair, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Flushes the DNS resolver cache and renews the DHCP lease. This is the first-line internet repair and should be tried before any reset."),
            new("reset-network", "Winsock and TCP/IP reset", "Repair", ProTier.Community, true, false, services.Network.DeepResetAsync,
                OperationRisk.Critical, EscalationLevel.SystemReset, RebootRequirement.Required, RollbackSupport.Limited,
                "Resets the Winsock catalog and TCP/IP stack. Destroys custom network filtering and requires a restart. Escalation level 4: only justified after a diagnosis indicates it."),
            new("repair-audio", "Restart Windows Audio", "Repair", ProTier.Community, true, false, services.Peripherals.RepairAudioAsync,
                OperationRisk.Safe, EscalationLevel.NonDestructiveRepair, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Restarts the Audio Endpoint Builder and Windows Audio services."),
            new("repair-bluetooth", "Restart Bluetooth service", "Repair", ProTier.Community, true, false, services.Peripherals.RepairBluetoothAsync,
                OperationRisk.Safe, EscalationLevel.NonDestructiveRepair, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Restarts the Bluetooth Support Service."),
            new("repair-printer", "Reset Print Spooler", "Repair", ProTier.Community, true, false, services.Peripherals.RepairPrinterAsync,
                OperationRisk.Destructive, EscalationLevel.NonDestructiveRepair, RebootRequirement.None, RollbackSupport.None,
                "Clears the print queue and restarts the spooler. Queued documents are discarded and cannot be recovered."),
            new("optimize-drives", "Media-aware drive optimization", "Storage", ProTier.Community, true, false, services.Optimization.OptimizeAsync,
                OperationRisk.Safe, EscalationLevel.NonDestructiveRepair, RebootRequirement.None, RollbackSupport.NotApplicable,
                "Lets Windows analyze and optimize fixed drives using its own media-aware policy.")
        };

        var map = new Dictionary<string, CatalogOperation>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            ValidateClassification(entry);
            if (map.ContainsKey(entry.Id))
                throw new InvalidOperationException($"Duplicate operation id '{entry.Id}' in the catalog.");
            map[entry.Id] = entry;
        }
        return new OperationCatalog(map, contracts);
    }

    /// <summary>Adds Pro-only operations after the Free registry exists, so the gate is visible in one place.</summary>
    public OperationCatalog WithProOperations(
        IReadOnlyList<CatalogOperation> proOperations)
    {
        ArgumentNullException.ThrowIfNull(proOperations);
        var map = new Dictionary<string, CatalogOperation>(_byId, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in proOperations)
        {
            if (entry.MinimumTier == ProTier.Community)
                throw new InvalidOperationException($"Pro operation '{entry.Id}' was declared with a free tier, which would let automation bypass the license gate.");
            ValidateClassification(entry);
            if (map.ContainsKey(entry.Id))
                throw new InvalidOperationException($"Duplicate operation id '{entry.Id}' in the catalog.");
            map[entry.Id] = entry;
        }
        // Carry the same registry forward: the Pro entries must resolve previews and verifications through the
        // one registry the catalog was composed with, not a second one.
        return new OperationCatalog(map, Contracts);
    }

    /// <summary>
    /// Refuses an entry whose read-only flag and risk disagree.
    /// </summary>
    /// <remarks>
    /// The engine gates preview and verification on <see cref="CatalogOperation.Risk"/>, while <c>--list-ops</c>
    /// and the batch planner report <see cref="CatalogOperation.ReadOnly"/>. An operation that writes but says
    /// "read-only" therefore skips the contract in the engine and misreports itself everywhere else. That is not a
    /// documentation defect to be noticed later; it is a build-breaking one.
    /// </remarks>
    private static void ValidateClassification(CatalogOperation entry)
    {
        if (entry.ReadOnly == (entry.Risk == OperationRisk.ReadOnly)) return;

        throw new InvalidOperationException(
            $"Operation '{entry.Id}' declares ReadOnly={entry.ReadOnly} but Risk={entry.Risk}. "
            + "A state-changing operation must not be declared read-only, and a read-only operation must not be classified above ReadOnly.");
    }

    /// <summary>Describes every operation for <c>--list-ops</c> and for runbook authoring.</summary>
    /// <remarks>
    /// Resolution goes through <see cref="ResolveContract"/> so previews and verifications registered in the
    /// contract registry are reflected. Describing the bare catalog entry instead reported every
    /// service-registered preview as absent, which made <c>--list-ops</c> claim a destructive operation had no
    /// preview while the engine would have refused to run it without one.
    /// </remarks>
    public IReadOnlyList<OperationDescriptor> Describe() =>
        _byId.Values
            .OrderBy(o => o.Category, StringComparer.Ordinal)
            .ThenBy(o => o.DisplayName, StringComparer.Ordinal)
            .Select(o => ResolveContract(o).ToDescriptor())
            .ToList();

    /// <summary>
    /// Resolves the full contract for one operation by merging what the catalog entry carries with what the
    /// services registered in this catalog's <see cref="Contracts"/> registry.
    /// </summary>
    /// <remarks>
    /// This lives on the catalog because the catalog owns the registry, and it is the one place the merge
    /// happens. The engine, the CLI and the interface all call it, so "what would this operation do" can never
    /// return two different answers depending on who is asking.
    /// </remarks>
    public OperationContract ResolveContract(CatalogOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var declared = operation.Preconditions;
        var registered = Contracts.FindPreconditions(operation.Id);
        return operation.ToContract() with
        {
            // Declared conditions first so the ones an author wrote are the ones reported first; the
            // environment checks registered by the services follow.
            Preconditions = registered.Count == 0 ? declared : [.. declared, .. registered],
            Preview = operation.Preview ?? Contracts.FindPreview(operation.Id),
            Verify = operation.Verify ?? Contracts.FindVerification(operation.Id)
        };
    }

    /// <summary>
    /// The full contract for one operation, or null when the id is unknown.
    /// </summary>
    /// <remarks>
    /// Delegates to the engine so the preview and verification registered at composition time are included. A
    /// contract assembled here without them would report a destructive operation as unpreviewable.
    /// </remarks>
    public OperationContract? ContractFor(string? id) =>
        TryGet(id, out var operation) ? ResolveContract(operation) : null;
}

public sealed record OperationDescriptor(
    string Id,
    string DisplayName,
    string Category,
    string MinimumTier,
    bool RequiresElevation,
    bool ReadOnly,
    string Risk,
    string Escalation,
    string Reboot,
    string Rollback,
    bool SupportsPreview,
    bool SupportsVerification,
    string Description);