using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class EventDiagnosticsService
{
    private readonly PowerShellRunner _ps;
    public EventDiagnosticsService(PowerShellRunner ps) => _ps = ps;

    /// <summary>One Error-level System event, materialised while the JSON document is open.</summary>
    private sealed record ErrorEvent(string Provider, int Id, string Message);

    public async Task<OperationResult> DiagnoseRecentErrorsAsync(OperationContext ctx, CancellationToken ct = default)
    {
        const string script = "Get-WinEvent -FilterHashtable @{LogName='System'; Level=2; StartTime=(Get-Date).AddDays(-3)} -ErrorAction SilentlyContinue | Select-Object -First 20 TimeCreated,ProviderName,Id,LevelDisplayName,Message | ConvertTo-Json -Compress";
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(30));

        // PowerShellJson.Read consults IsNoResults first: Get-WinEvent exits non-zero with empty output when
        // nothing matches the filter, and that is a machine with no recent errors, not a broken query. The
        // first version of this diagnostic read that exit code as "could not be queried" (BUG-021), which
        // reported every healthy machine as unreadable.
        var parsed = PowerShellJson.Read(result, MapEvent, _ => true, "recent System error events");

        if (parsed.Status == QueryOutputStatus.Failed)
        {
            ctx.Log(DiagnosticSeverity.Warning, "Recent Windows System event errors could not be queried.");
            return ctx.Complete(OperationResultKind.Information, "Windows event log query was unavailable.");
        }

        if (parsed.Status == QueryOutputStatus.Malformed)
        {
            // The query produced output but it could not be read. The output was non-empty, so events almost
            // certainly exist; what cannot be claimed is the detail. The previous wording said the details
            // "were captured in the report", which was false whenever parsing failed.
            ctx.Find(DiagnosticSeverity.Warning, "Recent System errors detected",
                "Windows reported one or more Error-level System events during the last three days, but their details could not be read from the query output.",
                "Review Event Viewer (System log) for the underlying provider and message.");
            ctx.Log(DiagnosticSeverity.Warning, "The System event query returned output WinTune could not parse, so individual events are not shown.");
            if (parsed.Detail is not null) ctx.Log(DiagnosticSeverity.Info, parsed.Detail);
            return ctx.Complete(OperationResultKind.UserActionRequired, "Recent System log errors were detected, but their details could not be parsed.");
        }

        if (parsed.Items.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Success, "No recent System log errors were returned for the selected window.");
            return ctx.Complete(OperationResultKind.Information, "No recent System log errors were returned.");
        }

        var providers = new List<string>();
        foreach (var error in parsed.Items)
        {
            providers.Add(error.Provider);
            ctx.Log(DiagnosticSeverity.Warning, $"Event {error.Id} ({error.Provider}): {error.Message}");
        }

        var distinctProviders = providers.Distinct().Take(3).ToArray();
        var sampleProviders = distinctProviders.Length > 0 ? string.Join(", ", distinctProviders) : "System";
        ctx.Find(DiagnosticSeverity.Warning, "Recent System errors detected",
            $"{parsed.Items.Count} error-level system event(s) recorded in the last 3 days (e.g., {sampleProviders}).",
            "Review Event Viewer (System log) for the underlying event details.");

        return ctx.Complete(OperationResultKind.UserActionRequired, "Recent System log errors were detected and captured in the report.");
    }

    private static ErrorEvent? MapEvent(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;

        var provider = element.TryGetProperty("ProviderName", out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString() ?? "System"
            : "System";
        var id = element.TryGetProperty("Id", out var idProp) && idProp.ValueKind == JsonValueKind.Number && idProp.TryGetInt32(out var idValue)
            ? idValue
            : 0;
        var rawMsg = element.TryGetProperty("Message", out var m) && m.ValueKind == JsonValueKind.String
            ? m.GetString() ?? ""
            : "";

        var cleanMsg = rawMsg.Replace("\r", " ").Replace("\n", " ").Trim();
        if (cleanMsg.Length > 120) cleanMsg = cleanMsg[..117] + "...";
        if (string.IsNullOrWhiteSpace(cleanMsg)) cleanMsg = "System error reported.";

        return new ErrorEvent(provider, id, cleanMsg);
    }
}
