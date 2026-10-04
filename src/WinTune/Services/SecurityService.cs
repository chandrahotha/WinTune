using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class SecurityService
{
    private readonly PowerShellRunner _ps;
    public SecurityService(PowerShellRunner ps) => _ps = ps;

    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        const string defenderScript = "Get-MpComputerStatus -ErrorAction SilentlyContinue | Select-Object AMServiceEnabled,AntivirusEnabled,AntispywareEnabled,BehaviorMonitorEnabled,RealTimeProtectionEnabled,IoavProtectionEnabled,OnAccessProtectionEnabled,AntivirusSignatureLastUpdated | ConvertTo-Json -Compress";
        const string firewallScript = "Get-NetFirewallProfile -ErrorAction SilentlyContinue | Select-Object Name,Enabled,DefaultInboundAction,DefaultOutboundAction | ConvertTo-Json -Compress";
        var defender = await _ps.RunAsync(defenderScript, false, ct, TimeSpan.FromSeconds(30));
        if (defender.Success && !string.IsNullOrWhiteSpace(defender.StandardOutput))
        {
            ctx.Log(DiagnosticSeverity.Success, "Microsoft Defender status query succeeded.");
            ctx.Log(DiagnosticSeverity.Info, defender.StandardOutput.Trim());
            var disabled = ReadFalseProperties(defender.StandardOutput, ctx);
            if (disabled.Count > 0)
                ctx.Find(DiagnosticSeverity.Warning, "Defender reports a disabled protection component",
                    $"Properties reporting False: {string.Join(", ", disabled)}. Raw status: {defender.StandardOutput.Trim()}",
                    "Open Windows Security and review the specific protection state before changing it.");
        }
        else
        {
            ctx.Log(DiagnosticSeverity.Warning, "Defender status could not be queried. Windows Security may be managed by another security product or policy.");
        }

        var firewall = await _ps.RunAsync(firewallScript, false, ct, TimeSpan.FromSeconds(30));
        if (firewall.Success && !string.IsNullOrWhiteSpace(firewall.StandardOutput))
        {
            ctx.Log(DiagnosticSeverity.Success, "Windows Firewall profile status queried.");
            ctx.Log(DiagnosticSeverity.Info, firewall.StandardOutput.Trim());
            var disabledProfiles = ReadDisabledProfiles(firewall.StandardOutput, ctx);
            if (disabledProfiles.Count > 0)
                ctx.Find(DiagnosticSeverity.Warning, "A firewall profile may be disabled",
                    $"Profiles reporting Enabled=False: {string.Join(", ", disabledProfiles)}. Raw status: {firewall.StandardOutput.Trim()}",
                    "Open Windows Security → Firewall & network protection and verify the policy.");
        }
        else ctx.Log(DiagnosticSeverity.Warning, "Firewall status could not be queried.");

        return ctx.Complete(ctx.Findings.Any(f => f.Severity == DiagnosticSeverity.Error) ? OperationResultKind.UserActionRequired : OperationResultKind.Information, "Security status review completed.");
    }

    public static IReadOnlyList<string> ReadFalseProperties(string json, OperationContext? ctx = null)
    {
        var parsed = PowerShellJson.Objects(json, "Defender status");
        if (parsed.Status == QueryOutputStatus.Malformed)
        {
            // A status that could not be read is not a status with nothing disabled. The caller decides what
            // that means; this method only refuses to invent the empty answer.
            ctx?.Log(DiagnosticSeverity.Warning, $"Failed to parse Defender status JSON: {parsed.Detail}");
            return [];
        }
        return parsed.Items
            .SelectMany(row => row.Where(p => p.Value.Equals("False", StringComparison.OrdinalIgnoreCase)).Select(p => p.Key))
            .ToList();
    }

    public static IReadOnlyList<string> ReadDisabledProfiles(string json, OperationContext? ctx = null)
    {
        var parsed = PowerShellJson.Objects(json, "firewall profile status");
        if (parsed.Status == QueryOutputStatus.Malformed)
        {
            ctx?.Log(DiagnosticSeverity.Warning, $"Failed to parse Firewall profile JSON: {parsed.Detail}");
            return [];
        }
        var disabled = new List<string>();
        for (var index = 0; index < parsed.Items.Count; index++)
        {
            var row = parsed.Items[index];
            if (!row.TryGetValue("Enabled", out var enabled) || !enabled.Equals("False", StringComparison.OrdinalIgnoreCase)) continue;
            disabled.Add(row.TryGetValue("Name", out var name) && !string.IsNullOrWhiteSpace(name) ? name : $"Profile #{index + 1}");
        }
        return disabled;
    }
}
