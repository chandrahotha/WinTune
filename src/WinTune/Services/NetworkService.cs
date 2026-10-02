using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class NetworkService
{
    private readonly JsonlLogger _logger;
    private readonly PowerShellRunner _ps;

    public NetworkService(JsonlLogger logger, IProcessExecutor processes)
    {
        _logger = logger;
        // Built over the injected executor so the elevated batches stay scriptable in tests.
        _ps = new PowerShellRunner(processes);
    }

    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var adapters = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .ToArray();
        ctx.Log(DiagnosticSeverity.Info, $"Network interfaces detected: {adapters.Length}");
        foreach (var adapter in adapters)
            ctx.Log(adapter.OperationalStatus == OperationalStatus.Up ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning,
                $"{adapter.Name}: {adapter.NetworkInterfaceType}, {adapter.OperationalStatus}");

        var active = adapters.FirstOrDefault(a => a.OperationalStatus == OperationalStatus.Up);
        if (active is null)
        {
            ctx.Find(DiagnosticSeverity.Error, "No active network adapter", "No operational Wi-Fi/Ethernet adapter was found.", "Check hardware, airplane mode and Device Manager.");
            return ctx.Complete(OperationResultKind.UserActionRequired, "No active network adapter detected.");
        }

        var props = active.GetIPProperties();
        var ipv4 = props.UnicastAddresses.FirstOrDefault(x => x.Address.AddressFamily == AddressFamily.InterNetwork)?.Address;
        var gateway = props.GatewayAddresses.Select(x => x.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        ctx.Log(ipv4 is null ? DiagnosticSeverity.Warning : DiagnosticSeverity.Success, ipv4 is null ? "No IPv4 address is assigned." : $"IPv4: {ipv4}");

        if (gateway is null)
        {
            ctx.Find(DiagnosticSeverity.Warning, "No IPv4 gateway", "The active interface has no IPv4 default gateway.", "Check DHCP, router availability and static network settings.");
        }
        else
        {
            try
            {
                using var ping = new Ping();
                using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                pingCts.CancelAfter(1500);
                var reply = await ping.SendPingAsync(gateway, TimeSpan.FromMilliseconds(1500), cancellationToken: pingCts.Token);
                ctx.Log(reply.Status == IPStatus.Success ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning, $"Gateway {gateway}: {reply.Status}");
            }
            catch (Exception ex)
            {
                ctx.Log(DiagnosticSeverity.Warning, $"Gateway test failed: {ex.Message}");
            }
        }

        try
        {
            var dns = await Dns.GetHostAddressesAsync("www.microsoft.com", ct);
            ctx.Log(dns.Length > 0 ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning, $"DNS resolution returned {dns.Length} address(es).");
        }
        catch (Exception ex)
        {
            ctx.Find(DiagnosticSeverity.Error, "DNS resolution failed", ex.Message, "Try Fix Internet to flush DNS and renew the DHCP lease.");
        }

        var internet = await TestHttpsAsync(ct, ctx);
        ctx.Log(internet ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning, internet ? "HTTPS internet connectivity test passed." : "HTTPS internet connectivity test failed.");
        if (!internet && !ctx.Findings.Any(f => f.Severity == DiagnosticSeverity.Error))
            ctx.Find(DiagnosticSeverity.Warning, "Internet reachability is unavailable", "Local networking appears present, but HTTPS connectivity failed.", "Check captive portals, VPN/proxy, firewall and the router/ISP.");

        _logger.Info("Network diagnosis completed", new { adapter = active.Name, ipv4 = ipv4?.ToString(), gateway = gateway?.ToString(), internet });
        return ctx.Complete(ctx.Findings.Any(f => f.Severity == DiagnosticSeverity.Error) ? OperationResultKind.UserActionRequired : OperationResultKind.Information, "Network diagnosis completed.");
    }

    public async Task<OperationResult> RepairAsync(OperationContext ctx, CancellationToken ct = default)
    {
        // Diagnose before changing anything so the before/after state is comparable in the report.
        ctx.Step("Diagnose connectivity before repair");
        var (dnsBefore, dnsBeforeDetail) = await TestDnsAsync(ct);
        var httpsBefore = await TestHttpsAsync(ct, ctx);
        ctx.Log(DiagnosticSeverity.Info, $"Before repair — DNS: {(dnsBefore ? "resolved" : "failed")} ({dnsBeforeDetail}); HTTPS: {(httpsBefore ? "reachable" : "unreachable")}.");

        // Both ipconfig calls run inside one elevated PowerShell session so internet repair costs the
        // user a single administrator approval instead of one per command.
        ctx.Step("Flush the DNS cache and renew the DHCP lease (one administrator approval)");
        var repair = await _ps.RunAsync(InternetRepairScript(), true, ct, TimeSpan.FromMinutes(6));
        var flushExit = MarkerReader.ReadInt(repair.StandardOutput, FlushExitMarker);
        var renewExit = MarkerReader.ReadInt(repair.StandardOutput, RenewExitMarker);
        var flushOk = flushExit == 0;
        var renewOk = renewExit == 0;
        ctx.Log(flushOk ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning, flushOk ? "DNS cache flushed." : $"DNS flush returned exit code {flushExit}.");
        ctx.Log(renewOk ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning, renewOk ? "DHCP renewal completed." : $"DHCP renewal returned exit code {renewExit}.");

        var beforeFindings = ctx.Findings.Count;
        var diagnosis = await DiagnoseAsync(ctx, ct);
        var newErrors = ctx.Findings.Skip(beforeFindings).Any(f => f.Severity == DiagnosticSeverity.Error);
        var (dnsOk, dnsDetail) = await TestDnsAsync(ct);
        var httpsOk = await TestHttpsAsync(ct, ctx);
        if (!flushOk) ctx.Find(DiagnosticSeverity.Warning, "DNS cache flush did not report success", $"ipconfig /flushdns returned exit code {flushExit}.", "Re-run Fix Internet; if it keeps failing, confirm the DNS Client (Dnscache) service is running.");
        if (!renewOk) ctx.Find(DiagnosticSeverity.Warning, "DHCP lease renewal did not report success", $"ipconfig /renew returned exit code {renewExit}.", "Confirm the adapter is set to obtain an IP address automatically, then retry.");

        // Verification is based on real reachability, not on the exit codes of the repair commands.
        var verified = dnsOk && httpsOk && !newErrors;
        if (!verified)
            ctx.Find(DiagnosticSeverity.Warning, "Post-repair verification did not fully pass",
                $"Before repair — DNS: {(dnsBefore ? "resolved" : "failed")}, HTTPS: {(httpsBefore ? "reachable" : "unreachable")}. After repair — DNS: {(dnsOk ? "resolved" : "failed")} ({dnsDetail}); HTTPS: {(httpsOk ? "reachable" : "unreachable")}; new errors: {(newErrors ? "yes" : "no")}.",
                "Re-run Fix Internet after checking VPN/proxy, firewall and the router before judging the result.");
        return diagnosis with
        {
            Kind = verified ? OperationResultKind.Fixed : OperationResultKind.UserActionRequired,
            Summary = verified
                ? $"Internet repair completed and verification passed (before: DNS {(dnsBefore ? "ok" : "failed")}, HTTPS {(httpsBefore ? "ok" : "failed")})."
                : $"Internet repair attempted; verification did not fully pass (before: DNS {(dnsBefore ? "ok" : "failed")}, HTTPS {(httpsBefore ? "ok" : "failed")})."
        };
    }

    private static readonly HttpClient SharedClient = new() { Timeout = TimeSpan.FromSeconds(5) };

    public async Task<OperationResult> DeepResetAsync(OperationContext ctx, CancellationToken ct = default)
    {
        ctx.Log(DiagnosticSeverity.Warning, "Deep network reset changes Winsock and TCP/IP state and normally requires a reboot.");
        // Both resets run inside one elevated PowerShell session, so the operation costs one approval.
        var reset = await _ps.RunAsync(DeepResetScript(), true, ct, TimeSpan.FromMinutes(6));
        var winsockExit = MarkerReader.ReadInt(reset.StandardOutput, WinsockExitMarker);
        var ipExit = MarkerReader.ReadInt(reset.StandardOutput, IpResetExitMarker);
        ctx.Log(winsockExit == 0 ? DiagnosticSeverity.Success : DiagnosticSeverity.Error, $"Winsock reset exit code: {winsockExit}");
        ctx.Log(ipExit == 0 ? DiagnosticSeverity.Success : DiagnosticSeverity.Error, $"TCP/IP reset exit code: {ipExit}");
        var ok = winsockExit == 0 && ipExit == 0;
        if (ok)
        {
            ctx.Find(DiagnosticSeverity.Warning, "Windows Restart Required",
                "Winsock catalog and TCP/IP stack were reset. Network stack re-initialization requires a full restart.",
                "Restart Windows to complete network stack re-initialization, then run Diagnose Network to verify connectivity.");
        }
        return ctx.Complete(ok ? OperationResultKind.Completed : OperationResultKind.Failed,
            ok ? "Deep network reset requested. Restart Windows to finalize re-initialization and verify connectivity." : "Deep network reset did not complete successfully.",
            rebootRequired: ok);
    }

    private static async Task<bool> TestHttpsAsync(CancellationToken ct, OperationContext? ctx = null)
    {
        try
        {
            using var response = await SharedClient.SendAsync(new HttpRequestMessage(HttpMethod.Head, "https://www.microsoft.com"), ct);
            return (int)response.StatusCode < 500;
        }
        catch (Exception ex)
        {
            ctx?.Log(DiagnosticSeverity.Warning, $"HTTPS connectivity check failed: {ex.GetType().Name} - {ex.Message}");
            return false;
        }
    }

    private static async Task<(bool Ok, string Detail)> TestDnsAsync(CancellationToken ct)
    {
        try
        {
            var addresses = await Dns.GetHostAddressesAsync("www.microsoft.com", ct);
            return (addresses.Length > 0, $"{addresses.Length} address(es)");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    internal const string FlushExitMarker = MarkerReader.Prefix + "FLUSH-EXIT=";
    internal const string RenewExitMarker = MarkerReader.Prefix + "RENEW-EXIT=";
    internal const string WinsockExitMarker = MarkerReader.Prefix + "WINSOCK-EXIT=";
    internal const string IpResetExitMarker = MarkerReader.Prefix + "IP-RESET-EXIT=";

    /// <summary>
    /// Flushes DNS and renews the DHCP lease in one elevated session. Windows has no API for batching UAC
    /// approvals, so grouping the whole repair into a single script is what keeps internet repair down to
    /// one approval instead of one per ipconfig invocation. Internal so tests can assert the batching and
    /// the result markers without running ipconfig.
    /// </summary>
    internal static string InternetRepairScript() =>
        """
        $ErrorActionPreference='Continue';
        $LASTEXITCODE=-1; $flush = & ipconfig.exe /flushdns 2>&1 | Out-String; $flushCode = $LASTEXITCODE; Write-Output $flush; Write-Output ('WINKKIT-FLUSH-EXIT=' + $flushCode);
        $LASTEXITCODE=-1; $renew = & ipconfig.exe /renew 2>&1 | Out-String; $renewCode = $LASTEXITCODE; Write-Output $renew; Write-Output ('WINKKIT-RENEW-EXIT=' + $renewCode);
        """;

    /// <summary>
    /// Resets Winsock and TCP/IP in one elevated session so the deep reset costs one approval.
    /// </summary>
    internal static string DeepResetScript() =>
        """
        $ErrorActionPreference='Continue';
        $LASTEXITCODE=-1; $winsock = & netsh.exe winsock reset 2>&1 | Out-String; $winsockCode = $LASTEXITCODE; Write-Output $winsock; Write-Output ('WINKKIT-WINSOCK-EXIT=' + $winsockCode);
        $LASTEXITCODE=-1; $tcpip = & netsh.exe int ip reset 2>&1 | Out-String; $tcpipCode = $LASTEXITCODE; Write-Output $tcpip; Write-Output ('WINKKIT-IP-RESET-EXIT=' + $tcpipCode);
        """;
}
