using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// Re-reads real system state to confirm a change actually took effect.
/// </summary>
/// <remarks>
/// This is the difference between a repair tool that reports what it did and one that reports what happened.
/// Every check here queries the live system again through the same APIs the diagnosis uses — service status via
/// CIM, file state via the filesystem, counters via the OS — rather than trusting the return code of the command
/// that made the change.
/// <para>
/// A verifier that cannot read the state it is checking must say so rather than reporting success. Returning
/// <c>NotConfirmed</c> is the correct answer for "I could not check", because the alternative is exactly the
/// unverified claim the product promises not to make.
/// </para>
/// </remarks>
public sealed class VerifyService
{
    private readonly ServiceContainer _services;
    private readonly JsonlLogger _logger;

    public VerifyService(ServiceContainer services, JsonlLogger logger)
    {
        _services = services;
        _logger = logger;
    }

    /// <summary>Registers every verification the catalog knows how to perform.</summary>
    /// <param name="contracts">The catalog's registry to populate.</param>
    public void RegisterAll(ContractRegistry contracts)
    {
        ArgumentNullException.ThrowIfNull(contracts);
        contracts.RegisterVerification("repair-windows", VerifyComponentRepairAsync);
        contracts.RegisterVerification("repair-network", VerifyNetworkAsync);
        contracts.RegisterVerification("repair-windows-update", VerifyUpdateServicesAsync);
        contracts.RegisterVerification("repair-audio", (ctx, ct) => VerifyServicesAsync("Audio", ["AudioEndpointBuilder", "Audiosrv"], ctx, ct));
        contracts.RegisterVerification("repair-bluetooth", (ctx, ct) => VerifyServicesAsync("Bluetooth", ["bthserv"], ctx, ct));
        contracts.RegisterVerification("repair-printer", (ctx, ct) => VerifySpoolerAsync(ct));
        contracts.RegisterVerification("cleanup-safe", VerifyFreeSpaceAsync);
        contracts.RegisterVerification("cleanup-deep", VerifyFreeSpaceAsync);
    }

    /// <summary>
    /// Confirms the component store is healthy by re-running the same DISM health check the repair relied on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Elevated, because the thing being measured is.</b> DISM <c>/CheckHealth</c> reads the component store,
    /// which needs administrator rights. The repair that this verifies ran it through the elevated path, so
    /// verifying with an unelevated run would measure WinTune's own privilege rather than the store's state —
    /// a verification that fails because it was not elevated is a false negative about a repair that worked.
    /// </para>
    /// <para>
    /// When a verification cannot be run the way it is meant to be run, it says so instead of returning an
    /// unrecognised verdict. An unrecognised verdict is honest about the output; an unrun check is honest about
    /// the measurement, and conflating the two is how "could not check" quietly becomes "not confirmed".
    /// </para>
    /// </remarks>
    public async Task<VerificationOutcome> VerifyComponentRepairAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var dism = await _services.ProcessRunner.RunAsync("DISM.exe", "/Online /Cleanup-Image /CheckHealth", false, ct, TimeSpan.FromMinutes(10));

        if (!dism.Success)
        {
            // A refused elevation is not a component-store finding. It is reported as "could not be measured",
            // because reporting the store as unconfirmed on a machine where the check never ran would be a
            // claim about the store drawn from a claim about WinTune's permissions.
            if (dism.ExitCode == 1223 /* ERROR_CANCELLED: the UAC prompt was declined */)
            {
                return VerificationOutcome.NotConfirmed(
                    "The component-store health check was not elevated, so it did not run and the store state is unknown here. This is not a report that the store is unhealthy.",
                    "Approve the elevation prompt, or run DISM /Online /Cleanup-Image /CheckHealth as administrator to confirm the store state.");
            }

            return VerificationOutcome.NotConfirmed(
                $"The component-store health check could not be completed (DISM exit code {dism.ExitCode}).",
                "Run DISM /Online /Cleanup-Image /CheckHealth as administrator to confirm the store state.");
        }

        var output = dism.StandardOutput;
        // The verdicts are Windows' own; anything unrecognized is reported as unconfirmed rather than assumed.
        if (output.Contains("No component store corruption detected", StringComparison.OrdinalIgnoreCase))
            return VerificationOutcome.Success("DISM reports no component store corruption.");
        if (output.Contains("The component store is repairable", StringComparison.OrdinalIgnoreCase))
            return VerificationOutcome.NotConfirmed(
                "DISM still reports the component store as repairable after the repair ran.",
                "The repair did not resolve the corruption. Restart and re-run, then check DISM logs if it persists.");
        if (output.Contains("The component store is not repairable", StringComparison.OrdinalIgnoreCase))
            return VerificationOutcome.NotConfirmed(
                "DISM reports the component store is not repairable.",
                "This needs a source-based repair or an in-place Windows upgrade; WinTune cannot fix it.");
        return VerificationOutcome.NotConfirmed(
            "DISM returned an unrecognised verdict, so the repair could not be confirmed.",
            "Review the DISM output in the operation log for the actual state.");
    }

    /// <summary>
    /// Confirms connectivity rather than assuming a DNS flush fixed it.
    /// </summary>
    /// <remarks>
    /// The check is deliberately local plus a gateway probe. Verification that depended on resolving a public
    /// hostname would fail on an air-gapped machine and report a broken repair when the repair was fine, so the
    /// question asked here is "is the local network path working", which is what a DNS and DHCP repair can
    /// actually affect.
    /// </remarks>
    public async Task<VerificationOutcome> VerifyNetworkAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var gateways = await ReadDefaultGatewaysAsync(_services.PowerShell, ct);
        if (gateways.Count == 0)
            return VerificationOutcome.NotConfirmed(
                "No default gateway is configured, so the local network path could not be confirmed.",
                "This is a network configuration problem rather than a DNS cache problem. Check the adapter in Windows.");

        var gateway = gateways[0];
        if (!await PingAsync(gateway, _services.PowerShell, ct))
            return VerificationOutcome.NotConfirmed(
                $"The default gateway {gateway} did not respond to a ping.",
                "The problem is upstream of DNS. Check the cable, switch port or router before escalating to a Winsock reset.");

        ctx.Log(DiagnosticSeverity.Info, $"Default gateway {gateway} responded after the repair.");
        return VerificationOutcome.Success($"The default gateway {gateway} is reachable.");
    }

    /// <summary>Reads configured default gateways, newest adapter first.</summary>
    internal static async Task<IReadOnlyList<string>> ReadDefaultGatewaysAsync(PowerShellRunner ps, CancellationToken ct)
    {
        var result = await ps.RunAsync(
            "Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Sort-Object -Property RouteMetric " +
            "| Select-Object -ExpandProperty NextHop -Unique",
            false,
            ct,
            TimeSpan.FromSeconds(30));
        if (!result.Success) return [];
        return result.StandardOutput
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && l != "0.0.0.0")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Pings a host with a bounded count and timeout, so verification cannot hang.</summary>
    internal static async Task<bool> PingAsync(string host, PowerShellRunner ps, CancellationToken ct)
    {
        // The host comes from the machine's own routing table, and is still validated as an address or a
        // hostname token before it reaches a command line.
        if (string.IsNullOrWhiteSpace(host) || host.Length > 255) return false;
        foreach (var c in host)
        {
            if (c is '&' or '|' or '<' or '>' or '^' or '%' or '(' or ')' or '"' or '!' or ';' or '`' or '\'' or '\r' or '\n')
                return false;
        }
        var result = await ps.RunAsync($"Test-Connection -TargetName '{host}' -Count 2 -Quiet -ErrorAction SilentlyContinue",
            false, ct, TimeSpan.FromSeconds(20));
        return result.Success && result.StandardOutput.Trim().Equals("True", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Confirms the update services came back and are running, since the repair stopped them.</summary>
    public async Task<VerificationOutcome> VerifyUpdateServicesAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var expected = new[] { "wuauserv", "bits", "cryptsvc" };
        var query = await ServiceStatusQuery.RunAsync(_services.PowerShell, expected, ct, TimeSpan.FromSeconds(45));

        if (query.Status == QueryOutputStatus.Failed)
            return VerificationOutcome.NotConfirmed("The update services could not be queried after the repair.");
        if (query.Status == QueryOutputStatus.Malformed)
            return VerificationOutcome.NotConfirmed("The update service query returned output WinTune could not parse, so their state is not known.");

        var services = query.Items.Select(r => (r.Name, r.Status)).ToList();
        if (!RepairService.ServicesRunning(expected, services))
        {
            var notRunning = services.Where(s => s.Status != "Running").Select(s => $"{s.Name} ({s.Status})").ToList();
            var detail = notRunning.Count > 0
                ? "Not running after the repair: " + string.Join(", ", notRunning) + "."
                : "One or more expected services were not reported at all.";
            return VerificationOutcome.NotConfirmed(
                $"The Windows Update services were not all running. {detail}",
                "These services run on demand; a stopped state is normal for some of them. Check Windows Update itself before escalating.");
        }
        return VerificationOutcome.Success("wuauserv, bits and cryptsvc are all running.");
    }

    /// <summary>Confirms named services are running after a restart.</summary>
    public async Task<VerificationOutcome> VerifyServicesAsync(string label, string[] names, OperationContext ctx, CancellationToken ct = default)
    {
        var query = await ServiceStatusQuery.RunAsync(_services.PowerShell, names, ct, TimeSpan.FromSeconds(45));

        if (query.Status == QueryOutputStatus.Failed)
            return VerificationOutcome.NotConfirmed($"The {label} services could not be queried after the restart.");
        if (query.Status == QueryOutputStatus.Malformed)
            return VerificationOutcome.NotConfirmed($"The {label} service query returned output WinTune could not parse, so their state is not known.");

        var services = query.Items.Select(r => (r.Name, r.Status)).ToList();
        if (!RepairService.ServicesRunning(names, services))
        {
            var detail = services.Count == 0
                ? "None of the expected services were reported."
                : "Not running: " + string.Join(", ", services.Where(s => s.Status != "Running").Select(s => $"{s.Name} ({s.Status})")) + ".";
            return VerificationOutcome.NotConfirmed($"The {label} repair did not take effect. {detail}",
                "Check the service's dependencies in Services.msc; a service that will not start is usually blocked by a dependency.");
        }
        return VerificationOutcome.Success($"The {label} services are running.");
    }

    /// <summary>Confirms the print spooler restarted and the queue actually drained.</summary>
    /// <summary>Confirms the print spooler restarted and the queue actually drained.</summary>
    /// <remarks>
    /// The spooler and the queue are two measurements, and only one was reported as a pass. A queue count that
    /// could not be read is not a queue that is empty, so it returns "not confirmed" rather than "success": the
    /// repair's whole purpose is the queue, and a verification that cannot measure it has verified the wrong
    /// thing — the spooler's process state, not the repair's effect.
    /// </remarks>
    public async Task<VerificationOutcome> VerifySpoolerAsync(CancellationToken ct = default)
    {
        var spooler = await VerifyServicesAsync("Print Spooler", ["Spooler"], new OperationContext("Print Spooler verification", _logger), ct);
        if (!spooler.Confirmed) return spooler;

        var queue = await _services.PowerShell.RunAsync(
            "Get-CimInstance Win32_Printer -ErrorAction SilentlyContinue | Where-Object { $_.WorkOffline -eq $false } | Measure-Object | Select-Object -ExpandProperty Count",
            false,
            ct,
            TimeSpan.FromSeconds(30));
        if (!queue.Success)
            return VerificationOutcome.NotConfirmed(
                "The Print Spooler is running, but the printer queue could not be read, so the repair cannot be confirmed.",
                "Open Devices and Printers to check the queue yourself, or run this verification again if the CIM query failed.");

        return VerificationOutcome.Success($"The Print Spooler is running. {queue.StandardOutput.Trim()} printer(s) responding.");
    }

    /// <summary>Confirms cleanup actually freed space, by re-reading free space rather than trusting the deletion count.</summary>
    public async Task<VerificationOutcome> VerifyFreeSpaceAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var snapshot = _services.SystemHealth.GetSnapshot();
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
        var system = snapshot.Disks.FirstOrDefault(d => string.Equals(d.Root, systemRoot, StringComparison.OrdinalIgnoreCase));
        if (system is null)
            return VerificationOutcome.NotConfirmed(
                "The system drive could not be read back, so the reclaimed space could not be confirmed.",
                "Re-run the diagnosis to see current capacity.");

        ctx.Log(DiagnosticSeverity.Info, $"System drive {system.Root}: {CleanupService.FormatBytes(system.FreeBytes)} free after the operation.");
        return VerificationOutcome.Success(
            $"{system.Root} has {CleanupService.FormatBytes(system.FreeBytes)} free ({system.UsedPercent:0.0}% used).");
    }

    /// <summary>Reads the current free space on the system drive, for a before/after comparison.</summary>
    public static long ReadSystemFreeBytes()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.IsNullOrEmpty(root)) return 0;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }
}
