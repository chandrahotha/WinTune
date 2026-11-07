using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class StorageService
{
    private readonly PowerShellRunner _ps;
    private readonly DuplicateFileService _duplicates;
    public StorageService(PowerShellRunner ps, DuplicateFileService duplicates) => (_ps, _duplicates) = (ps, duplicates);

    public async Task<OperationResult> AnalyzeAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToArray();
        foreach (var drive in drives)
        {
            var pct = drive.TotalSize <= 0 ? 0 : 100d * (drive.TotalSize - drive.AvailableFreeSpace) / drive.TotalSize;
            var severity = pct >= 95 ? DiagnosticSeverity.Error : pct >= 90 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Success;
            ctx.Log(severity, $"{drive.Name} {drive.DriveFormat}: {pct:0.0}% used; {CleanupService.FormatBytes(drive.AvailableFreeSpace)} free.");
            if (severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error)
                ctx.Find(severity, $"Drive {drive.Name} is nearly full", $"{pct:0.0}% is used.", "Run Cleanup and Large File Analysis before deleting user data.");
        }
        var media = await GetMediaMapAsync(ct);
        foreach (var kv in media) ctx.Log(DiagnosticSeverity.Info, $"{kv.Key}: {kv.Value}");
        if (!await GetMediaMapReadableAsync(ct))
            ctx.Log(DiagnosticSeverity.Warning, "Disk media type and bus type could not be read for this run, so they are not being reported. Try the operation again and check the local audit log.");
        var health = await _ps.RunAsync("Get-PhysicalDisk -ErrorAction SilentlyContinue | Select-Object FriendlyName,HealthStatus,OperationalStatus,MediaType,Size | ConvertTo-Json -Compress", false, ct, TimeSpan.FromSeconds(30));
        if (!health.Success)
        {
            // A disk query that could not be read is not a machine with no disks. Reporting nothing here would
            // leave the capacity analysis looking complete when its hardware half never ran.
            ctx.Log(DiagnosticSeverity.Warning, "Physical disk health could not be read for this run, so it is not being reported as healthy or as unhealthy. Try the operation again and check the local audit log.");
        }
        else if (!string.IsNullOrWhiteSpace(health.StandardOutput))
        {
            var hIndex = 0;
            foreach (var disk in ParseJsonObjects(health.StandardOutput, ctx))
            {
                hIndex++;
                var name = disk.TryGetValue("FriendlyName", out var friendly) && friendly.Trim().Length > 0 ? friendly.Trim() : $"Disk {hIndex}";
                var status = disk.TryGetValue("HealthStatus", out var hs) && hs.Length > 0 ? hs : "Unknown";
                var operational = disk.TryGetValue("OperationalStatus", out var ops) && ops.Length > 0 ? ops : "Unknown";
                ctx.Log(string.Equals(status, "OK", StringComparison.OrdinalIgnoreCase) ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning,
                    $"Physical disk {name}: health={status}; operational={operational}.");
            }
        }
        return ctx.Complete(ctx.Findings.Any(f => f.Severity == DiagnosticSeverity.Error) ? OperationResultKind.UserActionRequired : OperationResultKind.Information, "Storage capacity and media types were analyzed.");
    }

    /// <summary>Returns structured StorageItems for all fixed logical drives.</summary>
    public IReadOnlyList<StorageItem> GetDriveStorageItems()
    {
        var list = new List<StorageItem>();
        try
        {
            var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToArray();
            foreach (var drive in drives)
            {
                var used = Math.Max(0, drive.TotalSize - drive.AvailableFreeSpace);
                var pct = drive.TotalSize <= 0 ? 0 : 100d * used / drive.TotalSize;
                var freeStr = CleanupService.FormatBytes(drive.AvailableFreeSpace);
                var totalStr = CleanupService.FormatBytes(drive.TotalSize);
                var note = $"{pct:0.0}% used • {freeStr} free of {totalStr} ({drive.DriveFormat})";
                var risk = pct >= 90 ? "High Usage" : "Normal";
                list.Add(new StorageItem("Drive Volume", drive.RootDirectory.FullName, used, risk, "Inspect", note));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("GetDriveStorageItems failed: {0}", ex.Message);
        }
        return list;
    }

    public async Task<IReadOnlyList<StorageItem>> FindLargeFilesAsync(string root, long minimumBytes, int maxResults, CancellationToken ct = default, Action<int>? onProgress = null) =>
        await Task.Run(() => ScanFiles(root, minimumBytes, maxResults, "Large file", "Review", "Large files are never auto-deleted.", ct, onProgress), ct);

    public Task<IReadOnlyList<StorageItem>> FindDuplicatesAsync(string root, long minimumBytes, int maxResults, CancellationToken ct = default, Action<int>? onProgress = null) =>
        _duplicates.FindAsync(root, minimumBytes, maxResults, ct, onProgress);

    public async Task<IReadOnlyDictionary<string,string>> GetMediaMapAsync(CancellationToken ct = default)
    {
        var (map, _) = await ReadMediaMapAsync(ct);
        return map;
    }

    /// <summary>
    /// The media/bus map plus whether the query itself was readable.
    /// </summary>
    /// <remarks>
    /// An empty map from a failed query would be indistinguishable from a machine whose disks report no media
    /// type, and the caller would then log nothing at all. Returning the readable flag lets the caller say
    /// "could not be read" instead of implying a successful scan that came back empty.
    /// </remarks>
    private async Task<(IReadOnlyDictionary<string, string> Map, bool Readable)> ReadMediaMapAsync(CancellationToken ct)
    {
        var result = await _ps.RunAsync("Get-PhysicalDisk -ErrorAction SilentlyContinue | Select-Object FriendlyName,MediaType,BusType | ConvertTo-Json -Compress", false, ct, TimeSpan.FromSeconds(30));
        var map = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if (!result.Success) return (map, false);
        if (string.IsNullOrWhiteSpace(result.StandardOutput)) return (map, true);

        var index = 0;
        foreach (var disk in ParseJsonObjects(result.StandardOutput))
        {
            index++;
            var name = disk.TryGetValue("FriendlyName", out var friendly) && friendly.Trim().Length > 0 ? friendly.Trim() : $"Disk {index}";
            var media = disk.TryGetValue("MediaType", out var mediaType) && mediaType.Length > 0 ? mediaType : "Unknown";
            var bus = disk.TryGetValue("BusType", out var busType) && busType.Length > 0 ? busType : "Unknown";
            var key = map.ContainsKey(name) ? $"{name} ({index})" : name;
            map[key] = $"MediaType={media}; BusType={bus}";
        }
        return (map, true);
    }

    private Task<bool> GetMediaMapReadableAsync(CancellationToken ct) =>
        ReadMediaMapAsync(ct).ContinueWith(t => t.Result.Readable, ct);

    /// <summary>Parses a PowerShell JSON document into flat string-valued rows.</summary>
    /// <remarks>
    /// Delegates to <see cref="PowerShellJson.Objects"/>. This used to be a second implementation of the same
    /// parsing, which is how two copies drift apart; there is now one, and it distinguishes malformed output from
    /// empty output so a broken query cannot read as a machine with no disks.
    /// </remarks>
    public static IReadOnlyList<IReadOnlyDictionary<string, string>> ParseJsonObjects(string json, OperationContext? ctx = null)
    {
        var parsed = PowerShellJson.Objects(json, "physical disk query");

        if (parsed.Status == QueryOutputStatus.Malformed)
        {
            ctx?.Log(DiagnosticSeverity.Warning,
                $"The disk query returned output WinTune could not parse, so nothing is known from it. "
                + $"This is a fault in the query or the host, not a finding about the machine. {parsed.Detail}");
        }

        return parsed.Items;
    }

    private static IReadOnlyList<StorageItem> ScanFiles(string root, long minimumBytes, int maxResults, string category, string risk, string notes, CancellationToken ct = default, Action<int>? onProgress = null)
    {
        var list = new List<StorageItem>();
        var scanned = 0;
        foreach (var file in FileSafety.EnumerateFilesSafe(root, ct, skipSystemDirectories: true))
        {
            ct.ThrowIfCancellationRequested();
            scanned++;
            if ((scanned % 1000) == 0) onProgress?.Invoke(scanned);
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length < minimumBytes) continue;
                list.Add(new StorageItem(category, file, info.Length, risk, "Open containing folder", notes));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("ScanFiles skipped {0}: {1}", file, ex.Message);
            }
        }
        return list.OrderByDescending(x => x.SizeBytes).Take(maxResults).ToArray();
    }
}
