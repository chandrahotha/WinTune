using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class DeviceService
{
    private readonly JsonlLogger _logger;
    private readonly PowerShellRunner _ps;

    public DeviceService(JsonlLogger logger, PowerShellRunner ps) => (_logger, _ps) = (logger, ps);

    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        const string script = "Get-PnpDevice -PresentOnly | Where-Object { $_.Status -ne 'OK' } | Select-Object Status,Class,FriendlyName,InstanceId,ProblemCode | ConvertTo-Json -Compress";
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(30));
        if (!result.Success)
        {
            ctx.Find(DiagnosticSeverity.Warning, "Device query failed", result.StandardError.Trim(), "Open Device Manager for deeper inspection.");
            return ctx.Complete(OperationResultKind.UserActionRequired, "Windows Plug and Play device state could not be queried.");
        }
        if (string.IsNullOrWhiteSpace(result.StandardOutput) || result.StandardOutput.Trim() == "[]")
        {
            ctx.Log(DiagnosticSeverity.Success, "No non-OK Plug and Play devices detected.");
            return ctx.Complete(OperationResultKind.Information, "Device health query found no non-OK devices.");
        }
        ctx.Find(DiagnosticSeverity.Warning, "Problem devices detected", "One or more Plug and Play devices have a non-OK status.", "Open Device Manager and identify the affected device before changing drivers.");
        ctx.Log(DiagnosticSeverity.Info, result.StandardOutput.Trim());
        _logger.Warn("Problem devices detected", new { result.StandardOutput });
        return ctx.Complete(OperationResultKind.UserActionRequired, "One or more devices require review.");
    }
}
