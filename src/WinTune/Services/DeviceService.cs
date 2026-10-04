using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class DeviceService
{
    private readonly JsonlLogger _logger;
    private readonly PowerShellRunner _ps;

    public DeviceService(JsonlLogger logger, PowerShellRunner ps) => (_logger, _ps) = (logger, ps);

    /// <summary>One non-OK Plug and Play device, materialised while the JSON document is open.</summary>
    private sealed record ProblemDevice(string Status, string Class, string FriendlyName, string InstanceId, string ProblemCode);

    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        const string script = "Get-PnpDevice -PresentOnly | Where-Object { $_.Status -ne 'OK' } | Select-Object Status,Class,FriendlyName,InstanceId,ProblemCode | ConvertTo-Json -Compress";
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(30));

        var parsed = PowerShellJson.Read(result, MapDevice, _ => true, "Plug and Play device query");
        if (parsed.Status == QueryOutputStatus.Failed)
        {
            ctx.Find(DiagnosticSeverity.Warning, "Device query failed", result.StandardError.Trim(), "Open Device Manager for deeper inspection.");
            return ctx.Complete(OperationResultKind.UserActionRequired, "Windows Plug and Play device state could not be queried.");
        }
        if (parsed.Status == QueryOutputStatus.Malformed)
        {
            // A query fault is not a healthy machine and not a faulty one. It is reported as what it is
            // rather than as "no problem devices", which is what the previous code did with unparseable output.
            ctx.Find(DiagnosticSeverity.Warning, "Device query output could not be parsed",
                parsed.Explanation ?? "The device query returned output WinTune could not parse, so nothing is known about device health from this source.",
                "This is a fault in the query or the host rather than a finding about the machine. Re-run the operation; the command log under %LOCALAPPDATA%\\WinTune\\logs holds the raw output.");
            return ctx.Complete(OperationResultKind.UserActionRequired, "Windows Plug and Play device state could not be read.");
        }
        if (parsed.Items.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Success, "No non-OK Plug and Play devices detected.");
            return ctx.Complete(OperationResultKind.Information, "Device health query found no non-OK devices.");
        }

        ctx.Find(DiagnosticSeverity.Warning, "Problem devices detected", "One or more Plug and Play devices have a non-OK status.", "Open Device Manager and identify the affected device before changing drivers.");
        foreach (var device in parsed.Items)
            ctx.Log(DiagnosticSeverity.Info, $"{device.FriendlyName} (class {device.Class}): status {device.Status}, problem code {device.ProblemCode}.");
        _logger.Warn("Problem devices detected", new { count = parsed.Items.Count });
        return ctx.Complete(OperationResultKind.UserActionRequired, "One or more devices require review.");
    }

    private static ProblemDevice? MapDevice(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        return new ProblemDevice(
            Str(element, "Status"),
            Str(element, "Class"),
            Str(element, "FriendlyName"),
            Str(element, "InstanceId"),
            Str(element, "ProblemCode"));
    }

    private static string Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}
