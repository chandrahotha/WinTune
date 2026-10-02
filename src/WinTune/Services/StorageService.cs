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
        var health = await _ps.RunAsync("Get-PhysicalDisk -ErrorAction SilentlyContinue | Select-Object FriendlyName,HealthStatus,OperationalStatus,MediaType,Size | ConvertTo-Json -Compress", false, ct, TimeSpan.FromSeconds(30));
        if (health.Success && !string.IsNullOrWhiteSpace(health.StandardOutput))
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
        var result = await _ps.RunAsync("Get-PhysicalDisk -ErrorAction SilentlyContinue | Select-Object FriendlyName,MediaType,BusType | ConvertTo-Json -Compress", false, ct, TimeSpan.FromSeconds(30));
        var map = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if (!result.Success || string.IsNullOrWhiteSpace(result.StandardOutput)) return map;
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
        return map;
    }

    public static IReadOnlyList<IReadOnlyDictionary<string, string>> ParseJsonObjects(string json, OperationContext? ctx = null)
    {
        var objects = new List<IReadOnlyDictionary<string, string>>();
        if (string.IsNullOrWhiteSpace(json)) return objects;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            var elements = root.ValueKind == System.Text.Json.JsonValueKind.Array
                ? root.EnumerateArray().ToArray()
                : new[] { root };
            foreach (var element in elements)
            {
                if (element.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in element.EnumerateObject())
                {
                    var value = prop.Value;
                    props[prop.Name] = value.ValueKind switch
                    {
                        System.Text.Json.JsonValueKind.String => value.GetString() ?? string.Empty,
                        System.Text.Json.JsonValueKind.True => "True",
                        System.Text.Json.JsonValueKind.False => "False",
                        System.Text.Json.JsonValueKind.Number => value.GetRawText(),
                        System.Text.Json.JsonValueKind.Null => string.Empty,
                        _ => value.GetRawText()
                    };
                }
                objects.Add(props);
            }
        }
        catch (Exception ex)
        {
            ctx?.Log(DiagnosticSeverity.Warning, $"Failed to parse storage JSON: {ex.GetType().Name} - {ex.Message}");
        }
        return objects;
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
