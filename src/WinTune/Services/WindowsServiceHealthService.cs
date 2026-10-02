using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class WindowsServiceHealthService
{
    private readonly PowerShellRunner _ps;
    public WindowsServiceHealthService(PowerShellRunner ps) => _ps = ps;

    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var critical = new[] {
            ("wuauserv", "Windows Update", false),
            ("bits", "Background Intelligent Transfer Service", false),
            ("cryptsvc", "Cryptographic Services", false),
            ("Dhcp", "DHCP Client", true),
            ("Dnscache", "DNS Client", true),
            ("WlanSvc", "WLAN AutoConfig", false),
            ("Spooler", "Print Spooler", false),
            ("Audiosrv", "Windows Audio", false),
            ("AudioEndpointBuilder", "Audio Endpoint Builder", false),
            ("bthserv", "Bluetooth Support Service", false)
        };
        var script = "Get-Service -Name wuauserv,bits,cryptsvc,Dhcp,Dnscache,WlanSvc,Spooler,Audiosrv,AudioEndpointBuilder,bthserv -ErrorAction SilentlyContinue | Select-Object Name,DisplayName,@{N='State';E={$_.Status.ToString()}},@{N='StartMode';E={$_.StartType.ToString()}} | ConvertTo-Json -Compress";
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(30));
        var rows = ParseServiceStates(result.StandardOutput, ctx);
        if (rows.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Warning, result.Success ? "Key Windows service inventory could not be parsed." : "Key Windows service inventory could not be queried.");
            if (!string.IsNullOrWhiteSpace(result.StandardOutput)) ctx.Log(DiagnosticSeverity.Info, result.StandardOutput.Trim());
            return ctx.Complete(OperationResultKind.Information, "Windows service health could not be fully queried.");
        }
        var map = critical.ToDictionary(x => x.Item1, x => x, StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var display = string.IsNullOrWhiteSpace(row.DisplayName) ? row.Name : row.DisplayName;
            if (row.State.Equals("Running", StringComparison.OrdinalIgnoreCase)) ctx.Log(DiagnosticSeverity.Success, $"{display}: Running / {row.StartMode}");
            else if (map.TryGetValue(row.Name, out var meta) && meta.Item3) ctx.Find(DiagnosticSeverity.Error, $"Critical service stopped: {display}", $"State={row.State}; StartMode={row.StartMode}.", "Open Services and restore the service according to Windows or organizational policy.");
            else ctx.Find(DiagnosticSeverity.Warning, $"Service not running: {display}", $"State={row.State}; StartMode={row.StartMode}.", "Verify whether the service is expected to run on this PC before changing it.");
        }
        return ctx.Complete(ctx.Findings.Any(f => f.Severity == DiagnosticSeverity.Error) ? OperationResultKind.UserActionRequired : OperationResultKind.Information, "Key Windows service health review completed.");
    }

    public static IReadOnlyList<(string Name, string DisplayName, string State, string StartMode)> ParseServiceStates(string json, OperationContext? ctx = null)
    {
        var rows = new List<(string Name, string DisplayName, string State, string StartMode)>();
        if (string.IsNullOrWhiteSpace(json)) return rows;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            var elements = root.ValueKind == System.Text.Json.JsonValueKind.Array ? root.EnumerateArray().ToArray() : new[] { root };
            foreach (var element in elements)
            {
                if (element.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                rows.Add((ReadString(element, "Name"), ReadString(element, "DisplayName"), ReadString(element, "State"), ReadString(element, "StartMode")));
            }
        }
        catch (Exception ex)
        {
            ctx?.Log(DiagnosticSeverity.Warning, $"Failed to parse Windows service states JSON: {ex.GetType().Name} - {ex.Message}");
            rows.Clear();
        }
        return rows;

        static string ReadString(System.Text.Json.JsonElement element, string property) =>
            element.TryGetProperty(property, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
    }
}
