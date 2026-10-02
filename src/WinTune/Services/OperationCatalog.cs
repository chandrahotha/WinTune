using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// One entry in the machine-readable operation registry that the CLI, runbooks, the batch queue and the
/// scheduler all resolve against.
/// </summary>
/// <param name="Id">Stable machine name, e.g. <c>full-check</c>. This is the name users script against, so it
/// must not change when the on-screen wording does.</param>
/// <param name="MinimumTier">The cheapest tier that may run this operation. Free operations are never gated:
/// the sacred rules promise all 22 base operations to every user forever.</param>
/// <param name="Execute">The service call. Every entry funnels through a real service method, so running an
/// operation headlessly executes exactly the code the cockpit runs, including its guardrails.</param>
public sealed record CatalogOperation(
    string Id,
    string DisplayName,
    string Category,
    ProTier MinimumTier,
    bool RequiresElevation,
    bool ReadOnly,
    Func<OperationContext, CancellationToken, Task<OperationResult>> Execute)
{
    public bool IsFree => MinimumTier == ProTier.None;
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

    private OperationCatalog(Dictionary<string, CatalogOperation> byId) => _byId = byId;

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
        return new OperationCatalog(map);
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

    public static OperationCatalog Build(ServiceContainer services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var entries = new List<CatalogOperation>
        {
            new("full-check", "Full system check", "Diagnostic", ProTier.None, false, true, services.Maintenance.FullCheckAsync),
            new("safe-maintenance", "Safe maintenance", "Cleanup", ProTier.None, false, false, services.Maintenance.SafeMaintenanceAsync),
            new("system-diagnose", "System health diagnostics", "Diagnostic", ProTier.None, false, true, services.SystemHealth.DiagnoseAsync),
            new("performance-analyze", "Performance bottleneck analysis", "Diagnostic", ProTier.None, false, true, services.Performance.AnalyzeAsync),
            new("device-diagnose", "Hardware and PnP diagnostics", "Diagnostic", ProTier.None, false, true, services.Devices.DiagnoseAsync),
            new("storage-analyze", "Drive capacity analysis", "Storage", ProTier.None, false, true, services.Storage.AnalyzeAsync),
            new("startup-analyze", "Startup program inventory", "System", ProTier.None, false, true, services.Startup.AnalyzeAsync),
            new("security-diagnose", "Defender and firewall health", "System", ProTier.None, false, true, services.Security.DiagnoseAsync),
            new("event-diagnostics", "Recent Windows error events", "Diagnostic", ProTier.None, false, true, services.Events.DiagnoseRecentErrorsAsync),
            new("power-diagnose", "Battery and power health", "System", ProTier.None, false, true, services.Power.DiagnoseAsync),
            new("windows-services", "Windows service health", "Diagnostic", ProTier.None, false, true, services.WindowsServices.DiagnoseAsync),
            new("network-diagnose", "Network diagnostics", "Diagnostic", ProTier.None, false, true, services.Network.DiagnoseAsync),
            new("peripherals-diagnose", "Audio, Bluetooth and printer health", "Diagnostic", ProTier.None, false, true, services.Peripherals.DiagnoseAsync),
            new("developer-analyze", "Developer cache analysis", "Cleanup", ProTier.None, false, true, services.Developer.AnalyzeAsync),
            new("docker-analyze", "Docker storage analysis", "Cleanup", ProTier.None, false, true, services.Docker.AnalyzeAsync),
            new("browsers-analyze", "Browser cache analysis", "Cleanup", ProTier.None, false, true, services.Browsers.AnalyzeAsync),
            new("battery-report", "Generate Windows battery report", "System", ProTier.None, false, false, services.Power.CreateBatteryReportAsync),

            new("cleanup-safe", "Safe cache cleanup", "Cleanup", ProTier.None, false, false, services.Cleanup.CleanSafeAsync),
            new("cleanup-deep", "Deep component cleanup", "Cleanup", ProTier.None, true, false, services.Cleanup.DeepCleanupAsync),
            new("recycle-bin", "Empty Recycle Bin", "Cleanup", ProTier.None, false, false, services.Cleanup.EmptyRecycleBinAsync),
            new("browser-cleanup", "Browser cache cleanup", "Cleanup", ProTier.None, false, false, services.Browsers.CleanCacheAsync),
            new("developer-cleanup", "Developer cache cleanup", "Cleanup", ProTier.None, false, false, services.Developer.CleanCachesAsync),
            new("docker-prune", "Docker safe prune", "Cleanup", ProTier.None, false, false, services.Docker.SafePruneAsync),

            new("repair-windows", "DISM and SFC component repair", "Repair", ProTier.None, true, false, services.Repair.RepairWindowsAsync),
            new("repair-windows-update", "Windows Update store repair", "Repair", ProTier.None, true, false, services.Repair.RepairWindowsUpdateAsync),
            new("repair-network", "DNS and DHCP internet repair", "Repair", ProTier.None, true, false, services.Network.RepairAsync),
            new("reset-network", "Winsock and TCP/IP reset", "Repair", ProTier.None, true, false, services.Network.DeepResetAsync),
            new("repair-audio", "Restart Windows Audio", "Repair", ProTier.None, true, false, services.Peripherals.RepairAudioAsync),
            new("repair-bluetooth", "Restart Bluetooth service", "Repair", ProTier.None, true, false, services.Peripherals.RepairBluetoothAsync),
            new("repair-printer", "Reset Print Spooler", "Repair", ProTier.None, true, false, services.Peripherals.RepairPrinterAsync),
            new("optimize-drives", "Media-aware drive optimization", "Storage", ProTier.None, true, false, services.Optimization.OptimizeAsync)
        };

        var map = new Dictionary<string, CatalogOperation>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (map.ContainsKey(entry.Id))
                throw new InvalidOperationException($"Duplicate operation id '{entry.Id}' in the catalog.");
            map[entry.Id] = entry;
        }
        return new OperationCatalog(map);
    }

    /// <summary>Adds Pro-only operations after the Free registry exists, so the gate is visible in one place.</summary>
    public OperationCatalog WithProOperations(
        IReadOnlyList<CatalogOperation> proOperations)
    {
        ArgumentNullException.ThrowIfNull(proOperations);
        var map = new Dictionary<string, CatalogOperation>(_byId, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in proOperations)
        {
            if (entry.MinimumTier == ProTier.None)
                throw new InvalidOperationException($"Pro operation '{entry.Id}' was declared with a free tier, which would let automation bypass the license gate.");
            if (map.ContainsKey(entry.Id))
                throw new InvalidOperationException($"Duplicate operation id '{entry.Id}' in the catalog.");
            map[entry.Id] = entry;
        }
        return new OperationCatalog(map);
    }

    /// <summary>Describes every operation for <c>--list-ops</c> and for runbook authoring.</summary>
    public IReadOnlyList<OperationDescriptor> Describe() =>
        _byId.Values
            .OrderBy(o => o.Category, StringComparer.Ordinal)
            .ThenBy(o => o.DisplayName, StringComparer.Ordinal)
            .Select(o => new OperationDescriptor(
                o.Id,
                o.DisplayName,
                o.Category,
                o.MinimumTier.ToString(),
                o.RequiresElevation,
                o.ReadOnly))
            .ToList();
}

public sealed record OperationDescriptor(
    string Id,
    string DisplayName,
    string Category,
    string MinimumTier,
    bool RequiresElevation,
    bool ReadOnly);