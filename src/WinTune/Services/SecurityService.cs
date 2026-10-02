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
        var falseProperties = new List<string>();
        if (string.IsNullOrWhiteSpace(json)) return falseProperties;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return falseProperties;
            foreach (var prop in doc.RootElement.EnumerateObject())
                if (prop.Value.ValueKind == System.Text.Json.JsonValueKind.False) falseProperties.Add(prop.Name);
        }
        catch (Exception ex)
        {
            ctx?.Log(DiagnosticSeverity.Warning, $"Failed to parse Defender status JSON: {ex.GetType().Name} - {ex.Message}");
        }
        return falseProperties;
    }

    public static IReadOnlyList<string> ReadDisabledProfiles(string json, OperationContext? ctx = null)
    {
        var disabled = new List<string>();
        if (string.IsNullOrWhiteSpace(json)) return disabled;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            var profiles = root.ValueKind == System.Text.Json.JsonValueKind.Array ? root.EnumerateArray().ToArray() : new[] { root };
            var index = 0;
            foreach (var profile in profiles)
            {
                index++;
                if (profile.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                if (!(profile.TryGetProperty("Enabled", out var enabled) && enabled.ValueKind == System.Text.Json.JsonValueKind.False)) continue;
                var name = profile.TryGetProperty("Name", out var nameProp) && nameProp.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(nameProp.GetString())
                    ? nameProp.GetString() ?? $"Profile #{index}"
                    : $"Profile #{index}";
                disabled.Add(name);
            }
        }
        catch (Exception ex)
        {
            ctx?.Log(DiagnosticSeverity.Warning, $"Failed to parse Firewall profile JSON: {ex.GetType().Name} - {ex.Message}");
        }
        return disabled;
    }
}
