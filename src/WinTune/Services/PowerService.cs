using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class PowerService
{
    private readonly IProcessExecutor _processes;
    private readonly PowerShellRunner _ps;
    public PowerService(IProcessExecutor processes, PowerShellRunner ps) => (_processes, _ps) = (processes, ps);

    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var result = await _ps.RunAsync("Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue | Select-Object BatteryStatus,EstimatedChargeRemaining,Name | ConvertTo-Json -Compress", false, ct, TimeSpan.FromSeconds(20));
        var battery = ParseBattery(result.StandardOutput, ctx);
        if (battery is null || !battery.IsPresent)
        {
            ctx.Log(DiagnosticSeverity.Info, "No WMI battery was reported. This is normal for desktops.");
            return ctx.Complete(OperationResultKind.Information, "Power/battery review completed.");
        }
        ctx.Log(DiagnosticSeverity.Info, $"Battery status: {battery.Status}; estimated charge: {battery.Percent}%; charging: {(battery.IsCharging ? "yes" : "no")}.");
        if (!battery.IsCharging && battery.Percent <= 15)
            ctx.Find(DiagnosticSeverity.Warning, "Battery charge is low", $"Estimated charge is {battery.Percent}%.", "Connect the AC adapter before running long repair operations.");
        ctx.Log(DiagnosticSeverity.Info, $"A detailed battery report can be generated with BATTERY REPORT; reports are saved as WinTune-Battery-<timestamp>.html in WinTune's own reports folder (for example, {BatteryReportPath(DateTimeOffset.Now)}).");
        return ctx.Complete(OperationResultKind.Information, "Battery and power status queried.");
    }

    public async Task<OperationResult> CreateBatteryReportAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var path = BatteryReportPath(DateTimeOffset.Now);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var result = await _processes.RunAsync("powercfg.exe", $"/batteryreport /output \"{path}\"", false, ct, TimeSpan.FromMinutes(2));
        if (result.Success && File.Exists(path))
        {
            ctx.Log(DiagnosticSeverity.Success, $"Battery report created: {path}");
            return ctx.Complete(OperationResultKind.Completed, "Battery report generated successfully.");
        }
        ctx.Find(DiagnosticSeverity.Warning, "Battery report could not be generated", result.StandardError.Trim(), "Run the operation on a portable Windows PC with battery reporting support.");
        return ctx.Complete(OperationResultKind.UserActionRequired, "Battery report was not created.");
    }

    public static string BatteryReportPath(DateTimeOffset when) =>
        Path.Combine(AppDataPaths.Resolve().ReportsDirectory, $"WinTune-Battery-{when:yyyyMMdd-HHmmss}.html");

    public static BatteryStatus? ParseBattery(string json, OperationContext? ctx = null)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            var element = root.ValueKind switch
            {
                System.Text.Json.JsonValueKind.Array when root.GetArrayLength() > 0 => root[0],
                System.Text.Json.JsonValueKind.Object => root,
                _ => default
            };
            if (element.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
            var code = element.TryGetProperty("BatteryStatus", out var status) && status.ValueKind == System.Text.Json.JsonValueKind.Number ? status.GetInt32() : -1;
            var percent = element.TryGetProperty("EstimatedChargeRemaining", out var pct) && pct.ValueKind == System.Text.Json.JsonValueKind.Number ? Math.Clamp(pct.GetInt32(), 0, 100) : -1;
            if (code < 0 && percent < 0) return null;
            var charging = code is >= 6 and <= 9;
            return new BatteryStatus(StatusText(code), percent < 0 ? 0 : percent, IsPresent: true, IsCharging: charging);
        }
        catch (Exception ex)
        {
            ctx?.Log(DiagnosticSeverity.Warning, $"Failed to parse battery JSON: {ex.GetType().Name} - {ex.Message}");
            return null;
        }
    }

    private static string StatusText(int code) => code switch
    {
        1 => "Other", 2 => "Unknown", 3 => "Fully charged", 4 => "Low", 5 => "Critical",
        6 => "Charging", 7 => "Charging and high", 8 => "Charging and low", 9 => "Charging and critical",
        10 => "Undefined", 11 => "Partially charged", _ => "Unknown"
    };
}
