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
        var names = critical.Select(x => x.Item1).ToArray();
        var query = await ServiceStatusQuery.RunAsync(_ps, names, ct, TimeSpan.FromSeconds(30));
        var rows = query.Items
            .Select(r => (r.Name, r.DisplayName, State: r.Status, StartMode: r.StartType))
            .ToList();
        if (query.Status is QueryOutputStatus.Malformed or QueryOutputStatus.Failed)
        {
            // A query fault is not a machine with healthy services, and reporting it as such would be the
            // inversion this diagnostic exists to avoid.
            ctx.Log(DiagnosticSeverity.Warning, query.Status == QueryOutputStatus.Failed
                ? "Key Windows service inventory could not be queried."
                : "Key Windows service inventory could not be parsed.");
            if (query.Detail is not null) ctx.Log(DiagnosticSeverity.Info, query.Detail);
            return ctx.Complete(OperationResultKind.Information, "Windows service health could not be fully queried.");
        }
        if (rows.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Warning, "The service inventory query returned no rows, so no service state could be reviewed.");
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
        var parsed = ServiceStatusQuery.Parse(json);
        if (parsed.Status is QueryOutputStatus.Malformed or QueryOutputStatus.Failed)
        {
            ctx?.Log(DiagnosticSeverity.Warning, $"Failed to parse Windows service states JSON: {parsed.Detail ?? parsed.Status.ToString()}");
            return [];
        }
        return parsed.Items.Select(r => (r.Name, r.DisplayName, r.Status, r.StartType)).ToList();
    }
}
