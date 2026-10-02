using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>A physical disk and the health indicators Windows exposes for it.</summary>
public sealed record DiskHealth(
    string FriendlyName,
    string MediaType,
    string BusType,
    string HealthStatus,
    string OperationalStatus,
    long SizeBytes,
    int? PowerOnHours,
    int? TemperatureCelsius)
{
    /// <summary>
    /// True when Windows reports a problem. Only an explicit status counts.
    /// </summary>
    /// <remarks>
    /// "Unspecified" is the value Windows reports when it has no SMART data, which is normal for a virtual disk,
    /// a RAID volume behind an array controller, or an NVMe in a slot the driver cannot reach. Treating that as
    /// healthy would be a claim nobody made, so the state is reported as-is and the summary says it is unknown.
    /// </remarks>
    public bool IsProblem => HealthStatus.Equals("Warning", StringComparison.OrdinalIgnoreCase)
                          || HealthStatus.Equals("Unhealthy", StringComparison.OrdinalIgnoreCase)
                          || HealthStatus.Equals("Failed", StringComparison.OrdinalIgnoreCase)
                          || HealthStatus.Equals("Unreachable", StringComparison.OrdinalIgnoreCase);

    public bool IsUnspecified => HealthStatus.Equals("Unspecified", StringComparison.OrdinalIgnoreCase);

    public string Summary => IsUnspecified
        ? $"{FriendlyName}: no health data is available ({MediaType}, {BusType})."
        : $"{FriendlyName}: {HealthStatus} ({MediaType}, {BusType}).";
}

/// <summary>A file that occupies meaningful space for a reason the user may not know about.</summary>
public sealed record FootprintEntry(string Category, string Path, long Bytes, string Detail, bool IsRemovableByUser);

/// <summary>Where the disk space went, and whether the hardware is reporting trouble.</summary>
public sealed record StorageFootprintReport(
    IReadOnlyList<DiskHealth> Disks,
    IReadOnlyList<FootprintEntry> Footprints,
    long TotalFootprintBytes,
    bool QueryFailed = false)
{
    public int ProblemDiskCount => Disks.Count(d => d.IsProblem);
    public int UnknownDiskCount => Disks.Count(d => d.IsUnspecified);

    public string Summary
    {
        get
        {
            if (QueryFailed) return "Storage health and footprint could not be read, so nothing is known about either.";
            var parts = new List<string>
            {
                $"{Disks.Count} physical disk(s), {ProblemDiskCount} reporting a problem"
            };
            if (UnknownDiskCount > 0)
                parts.Add($"{UnknownDiskCount} with no health data (normal for virtual disks and RAID volumes)");
            if (Footprints.Count > 0)
                parts.Add($"{TotalFootprintBytes / (1024 * 1024 * 1024):N1} GB in reclaimable system footprints");
            return string.Join("; ", parts) + ".";
        }
    }
}

/// <summary>
/// Storage health indicators and the space taken by files Windows creates and nobody thinks about.
/// </summary>
/// <remarks>
/// Read-only. Two things are deliberately separated.
/// <para>
/// <b>Health is not prediction.</b> Windows exposes a health status and, where the driver allows it, a
/// temperature and a power-on hour count. Those are indicators. A healthy status today is not a promise that
/// the disk will be healthy tomorrow, and this never converts one into the other. A disk reporting no data at
/// all is reported as unknown, because that is what it is.
/// </para>
/// <para>
/// <b>Footprint is not junk.</b> The hibernation file, <c>Windows.old</c>, a virtual disk and the WSL store are
/// all things the user may be relying on. Each is reported with what it is and what removing it would mean, and
/// every one is left to the user. Nothing here deletes anything, and a footprint entry is never described as
/// waste.
/// </para>
/// </remarks>
public sealed class StorageHealthService
{
    internal const int MaxFootprints = 40;

    private readonly PowerShellRunner _ps;
    private readonly JsonlLogger _logger;

    public StorageHealthService(PowerShellRunner ps, JsonlLogger logger)
    {
        _ps = ps;
        _logger = logger;
    }

    /// <summary>Reports disk health and the reclaimable system footprints.</summary>
    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        if (report.QueryFailed)
        {
            ctx.Find(DiagnosticSeverity.Error, "Storage information could not be read",
                "The query for physical disk health did not complete, so nothing is known about the state of the drives in this machine.",
                "This is a fault in the query or the host rather than a finding about the machine.");
            return ctx.Complete(OperationResultKind.Failed, report.Summary);
        }

        foreach (var disk in report.Disks.Where(d => d.IsProblem))
        {
            ctx.Find(DiagnosticSeverity.Error, $"Disk reporting a problem: {disk.FriendlyName}",
                $"Windows reports the health status as {disk.HealthStatus} (operational status {disk.OperationalStatus}). This is a health indicator, not a prediction of when the disk will fail.",
                $"Back up anything that cannot be replaced, then run {disk.FriendlyName}'s manufacturer diagnostics. Replace the drive if the status does not return to healthy.");
        }

        foreach (var disk in report.Disks.Where(d => d.IsUnspecified))
        {
            ctx.Log(DiagnosticSeverity.Info,
                $"{disk.FriendlyName} reports no SMART health data. This is expected for a virtual disk, a RAID volume behind an array controller, or a slot the driver cannot reach — it is not evidence of a problem.");
        }

        foreach (var footprint in report.Footprints.OrderByDescending(f => f.Bytes))
        {
            ctx.Find(DiagnosticSeverity.Info, $"{footprint.Category}: {CleanupService.FormatBytes(footprint.Bytes)}",
                $"{footprint.Detail} Location: {footprint.Path}",
                footprint.IsRemovableByUser
                    ? "WinTune does not remove this. Use the system's own tool if you decide it is no longer needed."
                    : "Not removable through normal means; it is managed by Windows.");
        }

        return ctx.Complete(
            report.ProblemDiskCount == 0 ? OperationResultKind.Information : OperationResultKind.UserActionRequired,
            report.Summary);
    }

    /// <summary>Reads disk health and footprints.</summary>
    public async Task<StorageFootprintReport> ReadAsync(CancellationToken ct = default)
    {
        const string diskScript = """
            Get-PhysicalDisk -ErrorAction SilentlyContinue |
              ForEach-Object {
                @(
                  [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.FriendlyName)))
                  [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.MediaType)))
                  [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.BusType)))
                  [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.HealthStatus)))
                  [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.OperationalStatus)))
                  [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.Size)))
                  [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string](Get-StorageReliabilityCounter -PhysicalDisk $_ -ErrorAction SilentlyContinue).Temperature))
                  [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]((Get-StorageReliabilityCounter -PhysicalDisk $_ -ErrorAction SilentlyContinue).PowerOnHours)))
                ) -join "`t"
              }
            """;

        var result = await _ps.RunAsync(diskScript, false, ct, TimeSpan.FromSeconds(60));
        if (!result.Success)
        {
            _logger.Warn("Physical disk query failed", new { error = result.StandardError });
            return new StorageFootprintReport([], [], 0, QueryFailed: true);
        }

        var disks = ParseDisks(result.StandardOutput);
        var footprints = await ReadFootprintsAsync(ct);
        return new StorageFootprintReport(disks, footprints, footprints.Sum(f => f.Bytes));
    }

    /// <summary>Parses the physical disk rows. Exposed for assertion without real hardware.</summary>
    internal static IReadOnlyList<DiskHealth> ParseDisks(string? output)
    {
        var disks = new List<DiskHealth>();
        foreach (var row in PowerShellTable.ParseRows(output))
        {
            var name = PowerShellTable.Decode(PowerShellTable.FieldAt(row, 0));
            if (string.IsNullOrWhiteSpace(name)) continue;
            disks.Add(new DiskHealth(
                name,
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 1)) ?? "Unknown",
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 2)) ?? "Unknown",
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 3)) ?? "Unknown",
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 4)) ?? "Unknown",
                long.TryParse(PowerShellTable.Decode(PowerShellTable.FieldAt(row, 5)), out var size) ? size : 0,
                int.TryParse(PowerShellTable.Decode(PowerShellTable.FieldAt(row, 7)), out var hours) ? hours : null,
                int.TryParse(PowerShellTable.Decode(PowerShellTable.FieldAt(row, 6)), out var temp) ? temp : null));
        }
        return disks;
    }

    /// <summary>
    /// Finds the large system files Windows creates, reporting each with what it is rather than as junk.
    /// </summary>
    private async Task<IReadOnlyList<FootprintEntry>> ReadFootprintsAsync(CancellationToken ct)
    {
        var found = new List<FootprintEntry>();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var systemDrive = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        void AddFile(string category, string path, string detail, bool userRemovable)
        {
            var size = SafeFileSize(path);
            if (size <= 0) return;
            found.Add(new FootprintEntry(category, path, size, detail, userRemovable));
        }

        void AddDirectory(string category, string path, string detail, bool userRemovable)
        {
            if (!Directory.Exists(path)) return;
            var size = SafeDirectorySize(path, ct);
            if (size <= 0) return;
            found.Add(new FootprintEntry(category, path, size, detail, userRemovable));
        }

        // Hibernation and the swap file: both are the size of installed memory by design, and both are removed
        // by turning off hibernation rather than by deleting a file.
        AddFile("Hibernation file", Path.Combine(systemDrive, "hiberfil.sys"),
            "Created so Fast Startup and hibernation work. Removing it disables both.", true);
        AddFile("Page file", Path.Combine(systemDrive, "pagefile.sys"),
            "Windows' virtual memory. Changing it affects how much can be committed, and is not a disk-space fix.", true);

        // Windows.old is the previous installation, kept for rollback.
        AddDirectory("Previous Windows installation", Path.Combine(Path.GetPathRoot(systemDrive) ?? "C:\\", "Windows.old"),
            "Kept by Windows so the previous version can be rolled back. Removing it is done through Storage settings, not by deleting the folder.", true);

        // Restore points occupy space in the shadow store rather than in a visible folder.
        var shadow = await ReadShadowStorageAsync(ct);
        if (shadow > 0)
            found.Add(new FootprintEntry("System Restore points", "Volume Shadow Copy", shadow,
                "Space reserved for restore points. Adjustable in System Protection; older points are rotated out automatically.", true));

        // Virtual disks and the WSL store are the two large things users forget exist.
        AddDirectory("WSL distributions", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages"),
            "Linux distribution data and application packages. Removing one deletes its filesystem.", false);

        var vhds = await ReadVirtualDisksAsync(ct);
        found.AddRange(vhds);

        return found.OrderByDescending(f => f.Bytes).Take(MaxFootprints).ToList();
    }

    private async Task<long> ReadShadowStorageAsync(CancellationToken ct)
    {
        const string script = "vssadmin list shadowstorage 2>$null | Select-String 'Used Shadow Storage' -SimpleMatch:$false";
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(30));
        if (!result.Success) return 0;
        return ParseUsedShadowStorageBytes(result.StandardOutput);
    }

    /// <summary>
    /// Extracts the used figure from <c>vssadmin list shadowstorage</c>.
    /// </summary>
    /// <remarks>
    /// The command reports a human-formatted size such as "1.20 GB", so the number is scaled by its own unit
    /// rather than assumed to be bytes. Reading "1.20" as bytes would report a rounding error as a fact.
    /// </remarks>
    internal static long ParseUsedShadowStorageBytes(string output)
    {
        foreach (var line in output.Split('\n'))
        {
            var text = line.Trim();
            if (text.Length == 0 || !text.Contains("Used Shadow Storage", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = text.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 2) continue;
            var figure = parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (figure.Length < 2) continue;
            if (!double.TryParse(figure[0], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var value)) continue;
            var scale = figure[1].ToLowerInvariant() switch
            {
                "tb" => 1024L * 1024 * 1024 * 1024,
                "gb" => 1024L * 1024 * 1024,
                "mb" => 1024L * 1024,
                "kb" => 1024L,
                _ => 1L
            };
            return (long)(value * scale);
        }
        return 0;
    }

    private async Task<IReadOnlyList<FootprintEntry>> ReadVirtualDisksAsync(CancellationToken ct)
    {
        const string script = """
            Get-VHD -ErrorAction SilentlyContinue |
              Select-Object -First LIMIT Path,Size,FileSize,VhdType |
              ForEach-Object {
                @(
                  [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.Path)))
                  [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.FileSize)))
                  [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]($_.VhdType)))
                ) -join "`t"
              }
            """;
        var result = await _ps.RunAsync(script.Replace("LIMIT", "20", StringComparison.Ordinal), false, ct, TimeSpan.FromSeconds(45));
        if (!result.Success)
        {
            _logger.Warn("Virtual disk query failed", new { error = result.StandardError });
            return [];
        }

        var entries = new List<FootprintEntry>();
        foreach (var row in PowerShellTable.ParseRows(result.StandardOutput))
        {
            var path = PowerShellTable.Decode(PowerShellTable.FieldAt(row, 0));
            if (string.IsNullOrWhiteSpace(path)) continue;
            var size = long.TryParse(PowerShellTable.Decode(PowerShellTable.FieldAt(row, 1)), out var bytes) ? bytes : 0;
            if (size <= 0) continue;
            var type = PowerShellTable.Decode(PowerShellTable.FieldAt(row, 2)) ?? "VHD";
            entries.Add(new FootprintEntry($"Virtual disk ({type})", path, size,
                "A virtual disk attached to or stored on this machine. Detaching is done with the tool that owns it.", false));
        }
        return entries;
    }

    private static long SafeFileSize(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static long SafeDirectorySize(string path, CancellationToken ct)
    {
        long total = 0;
        foreach (var file in FileSafety.EnumerateFilesSafe(path, ct))
        {
            ct.ThrowIfCancellationRequested();
            var size = SafeFileSize(file);
            if (size > 0) total += size;
        }
        return total;
    }
}
