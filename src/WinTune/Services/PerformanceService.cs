using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class PerformanceService
{
    private readonly PowerShellRunner _ps;
    public PerformanceService(PowerShellRunner ps) => _ps = ps;

    public async Task<OperationResult> AnalyzeAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var cpuTask = _ps.RunAsync("(Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average", false, ct, TimeSpan.FromSeconds(30));
        var osTask = _ps.RunAsync("$o=Get-CimInstance Win32_OperatingSystem; [pscustomobject]@{Total=$o.TotalVisibleMemorySize*1KB; Free=$o.FreePhysicalMemory*1KB} | ConvertTo-Json -Compress", false, ct, TimeSpan.FromSeconds(30));
        // Await the tasks again rather than reading .Result: this keeps the failure mode an awaitable
        // exception instead of a synchronously thrown AggregateException.
        var cpuResult = await cpuTask;
        var osResult = await osTask;
        var cpu = ParseDouble(cpuResult.StandardOutput);
        if (cpu.HasValue)
        {
            var sev = cpu.Value >= 90 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Success;
            ctx.Log(sev, $"CPU load: {cpu.Value:0}%");
            if (sev == DiagnosticSeverity.Warning)
                ctx.Find(sev, "High CPU Load Detected", $"CPU utilization is {cpu.Value:0}%.", "Check Task Manager or Resource Monitor for heavy background processes.");
        }
        else ctx.Log(DiagnosticSeverity.Warning, "CPU load could not be measured.");

        var memoryText = osResult.StandardOutput.Trim();
        if (!string.IsNullOrWhiteSpace(memoryText)) ctx.Log(DiagnosticSeverity.Info, $"Memory measurement: {memoryText}");

        // The memory query is parsed rather than only logged, so a query that returns unparseable output is
        // visible as a measurement fault instead of passing through as raw text nobody reads.
        var memory = PowerShellJson.Objects(osResult.StandardOutput, "memory measurement");
        if (memory.Status == QueryOutputStatus.Malformed)
            ctx.Log(DiagnosticSeverity.Warning, "The memory measurement could not be parsed, so no memory figures are reported from this source.");
        else if (memory.Items.Count > 0)
        {
            var row = memory.Items[0];
            if (TryBytes(row, "Total", out var total) && TryBytes(row, "Free", out var free))
                ctx.Log(DiagnosticSeverity.Info, $"Physical memory: {CleanupService.FormatBytes(total)} total, {CleanupService.FormatBytes(free)} free.");
        }

        var disk = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).OrderByDescending(d => d.TotalSize - d.AvailableFreeSpace).FirstOrDefault();
        if (disk is not null)
        {
            var pct = disk.TotalSize == 0 ? 0 : 100d * (disk.TotalSize - disk.AvailableFreeSpace) / disk.TotalSize;
            var sev = pct >= 90 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Success;
            ctx.Log(sev, $"Most-used fixed drive: {disk.Name} at {pct:0.0}% used.");
            if (sev == DiagnosticSeverity.Warning)
                ctx.Find(sev, $"Drive {disk.Name} High Usage", $"{pct:0.0}% is used.", "Run Cleanup or Storage analysis to reclaim disk space.");
        }
        ctx.Log(DiagnosticSeverity.Info, "WinTune does not kill processes or disable startup applications automatically. Review is required before those changes.");
        return ctx.Complete(ctx.Findings.Any(f => f.Severity == DiagnosticSeverity.Error) ? OperationResultKind.UserActionRequired : OperationResultKind.Information, "Performance analysis completed.");
    }

    private static double? ParseDouble(string text) => double.TryParse(text.Trim(), out var value) ? value : null;

    private static bool TryBytes(IReadOnlyDictionary<string, string> row, string key, out long value)
    {
        value = 0;
        return row.TryGetValue(key, out var text) && long.TryParse(text, out value);
    }
}
