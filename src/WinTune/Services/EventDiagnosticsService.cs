using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class EventDiagnosticsService
{
    private readonly PowerShellRunner _ps;
    public EventDiagnosticsService(PowerShellRunner ps) => _ps = ps;

    public async Task<OperationResult> DiagnoseRecentErrorsAsync(OperationContext ctx, CancellationToken ct = default)
    {
        const string script = "Get-WinEvent -FilterHashtable @{LogName='System'; Level=2; StartTime=(Get-Date).AddDays(-3)} -ErrorAction SilentlyContinue | Select-Object -First 20 TimeCreated,ProviderName,Id,LevelDisplayName,Message | ConvertTo-Json -Compress";
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(30));
        if (!result.Success)
        {
            ctx.Log(DiagnosticSeverity.Warning, "Recent Windows System event errors could not be queried.");
            return ctx.Complete(OperationResultKind.Information, "Windows event log query was unavailable.");
        }
        if (string.IsNullOrWhiteSpace(result.StandardOutput) || result.StandardOutput.Trim() == "[]")
        {
            ctx.Log(DiagnosticSeverity.Success, "No recent System log errors were returned for the selected window.");
            return ctx.Complete(OperationResultKind.Information, "No recent System log errors were returned.");
        }

        try
        {
            using var doc = JsonDocument.Parse(result.StandardOutput);
            var root = doc.RootElement;
            var elements = root.ValueKind == JsonValueKind.Array
                ? root.EnumerateArray().ToList()
                : [root];

            var providers = new List<string>();
            foreach (var elem in elements)
            {
                var provider = elem.TryGetProperty("ProviderName", out var p) ? p.GetString() ?? "System" : "System";
                var id = elem.TryGetProperty("Id", out var idProp) && idProp.TryGetInt32(out var idVal) ? idVal : 0;
                var rawMsg = elem.TryGetProperty("Message", out var m) ? m.GetString() ?? "" : "";

                var cleanMsg = rawMsg.Replace("\r", " ").Replace("\n", " ").Trim();
                if (cleanMsg.Length > 120) cleanMsg = cleanMsg[..117] + "...";
                if (string.IsNullOrWhiteSpace(cleanMsg)) cleanMsg = "System error reported.";

                providers.Add(provider);
                ctx.Log(DiagnosticSeverity.Warning, $"Event {id} ({provider}): {cleanMsg}");
            }

            var distinctProviders = providers.Distinct().Take(3).ToArray();
            var sampleProviders = distinctProviders.Length > 0 ? string.Join(", ", distinctProviders) : "System";
            ctx.Find(DiagnosticSeverity.Warning, "Recent System errors detected",
                $"{elements.Count} error-level system event(s) recorded in the last 3 days (e.g., {sampleProviders}).",
                "Review Event Viewer (System log) for the underlying event details.");
        }
        catch
        {
            ctx.Find(DiagnosticSeverity.Warning, "Recent System errors detected",
                "Windows reported one or more Error-level System events during the last three days.",
                "Review Event Viewer for the underlying provider and message.");
            ctx.Log(DiagnosticSeverity.Info, "System event details were captured in the report.");
        }

        return ctx.Complete(OperationResultKind.UserActionRequired, "Recent System log errors were detected and captured in the report.");
    }
}
