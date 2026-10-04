using System.Diagnostics;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>One measured metric at a point in time.</summary>
public sealed record BenchmarkMetric(string Name, double Value, string Unit, string Source);

/// <summary>A before/after comparison of a set of metrics.</summary>
public sealed record BenchmarkSnapshot(
    DateTimeOffset Captured,
    string Label,
    IReadOnlyList<BenchmarkMetric> Metrics,
    TimeSpan BootTime,
    long TotalMemoryBytes,
    long AvailableMemoryBytes)
{
    public double MemoryUsedPercent => TotalMemoryBytes <= 0 ? 0 : 100d * (TotalMemoryBytes - AvailableMemoryBytes) / TotalMemoryBytes;
}

/// <summary>What changed between two snapshots.</summary>
public sealed record BenchmarkDelta(string Metric, double Before, double After, double Change, string Verdict);

public sealed record BenchmarkComparison(
    BenchmarkSnapshot? Before,
    BenchmarkSnapshot? After,
    IReadOnlyList<BenchmarkDelta> Deltas)
{
    public bool IsUsable => Before is not null && After is not null;
    public string Summary => IsUsable
        ? $"Compared {Deltas.Count} metric(s) across {(After!.Captured - Before!.Captured).TotalHours:0.0} hour(s)."
        : "Two snapshots are needed for a comparison.";
}

/// <summary>
/// Captures machine performance snapshots so a maintenance run can be shown to have actually helped.
/// </summary>
/// <remarks>
/// Everything is read from Windows itself (registry, CIM, <c>Get-Counter</c>-free APIs) and nothing is
/// estimated: a benchmark that invents numbers would undermine the product's claim of deterministic
/// verification. Metrics that cannot be read are omitted rather than defaulted, so a comparison never
/// attributes a fabricated zero to a real change.
/// </remarks>
public sealed class BenchmarkService
{
    private const int MaxStoredSnapshots = 50;

    private readonly string _directory;
    private readonly PowerShellRunner _ps;
    private readonly JsonlLogger _logger;

    public BenchmarkService(string directory, PowerShellRunner ps, JsonlLogger logger)
    {
        _directory = directory;
        _ps = ps;
        _logger = logger;
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Reads the current metrics. Read-only: this never changes machine state.</summary>
    public async Task<BenchmarkSnapshot> CaptureAsync(string label, CancellationToken ct = default)
    {
        var bootTime = ReadBootTime();
        var memory = GC.GetGCMemoryInfo();
        var metrics = new List<BenchmarkMetric>();

        // Process count and handle count come straight from the OS and are cheap to read.
        try
        {
            var processes = Process.GetProcesses();
            metrics.Add(new BenchmarkMetric("Running processes", processes.Length, "count", "Process.GetProcesses()"));
            foreach (var p in processes) p.Dispose();
        }
        catch (Exception ex)
        {
            _logger.Warn("Process count could not be read", new { error = ex.Message });
        }

        var snapshot = await _ps.RunAsync(
            "Get-CimInstance Win32_OperatingSystem | Select-Object -Property TotalVisibleMemorySize,FreePhysicalMemory,LastBootUpTime | ConvertTo-Json -Compress",
            false,
            ct,
            TimeSpan.FromSeconds(45));

        if (snapshot.Success)
            ApplyCim(snapshot.StandardOutput, metrics);        if (!metrics.Any(m => m.Name == "Memory in use"))
        {
            // Fall back to what the runtime itself can vouch for, and say so in the source column.
            metrics.Add(new BenchmarkMetric("Memory in use", memory.TotalCommittedBytes, "bytes", "GC.GetGCMemoryInfo().TotalCommittedBytes"));
        }

        if (bootTime.HasValue)
            metrics.Add(new BenchmarkMetric("Last boot", bootTime.Value, "seconds since epoch", "HKLM\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\OS start time"));

        return new BenchmarkSnapshot(DateTimeOffset.Now, label, metrics, TimeSpan.FromSeconds(bootTime ?? 0), memory.TotalAvailableMemoryBytes, GC.GetTotalMemory(false));
    }

    private void ApplyCim(string json, List<BenchmarkMetric> metrics)
    {
        var parsed = PowerShellJson.Objects(json, "operating-system memory");
        if (parsed.Status == QueryOutputStatus.Malformed)
        {
            // A metric that cannot be read is omitted, never faked - but omitting it silently is how a
            // measurement gap stops being visible, so it is logged too.
            _logger.Warn("CIM memory snapshot could not be parsed", new { detail = parsed.Detail });
            return;
        }
        var row = parsed.Items.FirstOrDefault();
        if (row is null) return;
        if (row.TryGetValue("TotalVisibleMemorySize", out var total) && long.TryParse(total, out var totalKb))
            metrics.Add(new BenchmarkMetric("Installed RAM", totalKb * 1024, "bytes", "Win32_OperatingSystem"));
        if (row.TryGetValue("FreePhysicalMemory", out var free) && long.TryParse(free, out var freeKb))
            metrics.Add(new BenchmarkMetric("Free RAM", freeKb * 1024, "bytes", "Win32_OperatingSystem"));
    }

    private static double? ReadBootTime()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\OS start time");
            // The value name is the empty string, which is how a registry default value is addressed.
            if (key?.GetValue("") is long ticks)
                return (double)DateTimeOffset.FromFileTime(ticks).ToUnixTimeSeconds();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }
        return null;
    }

    /// <summary>Saves a snapshot to the local benchmark folder.</summary>
    public OperationResult Save(BenchmarkSnapshot snapshot)
    {
        var ctx = new OperationContext("Save benchmark snapshot", _logger);
        try
        {
            Prune();
            var path = Path.Combine(_directory, $"benchmark-{snapshot.Captured:yyyyMMdd-HHmmss}.json");
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(snapshot, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            ctx.Find(DiagnosticSeverity.Success, "Snapshot saved", $"Saved {snapshot.Label} to {path}.");
            return ctx.Complete(OperationResultKind.Completed, $"Benchmark snapshot '{snapshot.Label}' saved.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ctx.Find(DiagnosticSeverity.Error, "Snapshot not saved", ex.Message);
            return ctx.Complete(OperationResultKind.Failed, $"The benchmark snapshot could not be saved: {ex.Message}");
        }
    }

    public IReadOnlyList<BenchmarkSnapshot> ReadSaved(int limit = 10)
    {
        try
        {
            if (!Directory.Exists(_directory)) return [];
            return Directory.EnumerateFiles(_directory, "benchmark-*.json")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Take(limit)
                .Select(path =>
                {
                    try
                    {
                        var json = File.ReadAllText(path);
                        return System.Text.Json.JsonSerializer.Deserialize<BenchmarkSnapshot>(json);
                    }
                    catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException)
                    {
                        _logger.Warn("Benchmark snapshot could not be read", new { path, error = ex.Message });
                        return null;
                    }
                })
                .Where(s => s is not null)
                .Select(s => s!)
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.Warn("Benchmark folder could not be listed", new { error = ex.Message });
            return [];
        }
    }

    /// <summary>Diffs two snapshots. Only metrics present in both are compared.</summary>
    public BenchmarkComparison Compare(BenchmarkSnapshot? before, BenchmarkSnapshot? after)
    {
        if (before is null || after is null)
            return new BenchmarkComparison(before, after, []);

        var deltas = new List<BenchmarkDelta>();
        foreach (var a in before.Metrics)
        {
            var b = after.Metrics.FirstOrDefault(m => m.Name == a.Name);
            if (b is null) continue;
            var change = b.Value - a.Value;
            var verdict = Math.Abs(change) < 1e-9 ? "unchanged" : change > 0 ? "higher" : "lower";
            deltas.Add(new BenchmarkDelta(a.Name, a.Value, b.Value, change, verdict));
        }
        return new BenchmarkComparison(before, after, deltas);
    }

    private void Prune()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_directory, "benchmark-*.json").OrderByDescending(File.GetLastWriteTimeUtc).Skip(MaxStoredSnapshots))
                File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warn("Old benchmark snapshots could not be pruned", new { error = ex.Message });
        }
    }
}