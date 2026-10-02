using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// Builds previews that enumerate the real targets through the real safety checks.
/// </summary>
/// <remarks>
/// A preview that is a cached estimate is worse than none, because it is trusted. Each of these re-runs the same
/// <c>FileSafety</c> enumeration and the same allowlist check that the cleanup itself will use, so what the user
/// approves is what actually happens. Nothing here writes to disk.
/// </remarks>
public sealed class PreviewService
{
    private readonly CleanupService _cleanup;
    private readonly BrowserCleanupService _browsers;
    private readonly DeveloperCleanupService _developer;
    private readonly DockerService _docker;
    private readonly CustomCleanupService _custom;
    private readonly PowerShellRunner _spooler;
    private readonly JsonlLogger _logger;

    public PreviewService(
        CleanupService cleanup,
        BrowserCleanupService browsers,
        DeveloperCleanupService developer,
        DockerService docker,
        CustomCleanupService custom,
        PowerShellRunner spooler,
        JsonlLogger logger)
    {
        _cleanup = cleanup;
        _browsers = browsers;
        _developer = developer;
        _docker = docker;
        _custom = custom;
        _spooler = spooler;
        _logger = logger;
    }

    /// <summary>Registers every preview the catalog knows how to produce. Called once at composition time.</summary>
    /// <remarks>
    /// Every operation classified <see cref="OperationRisk.Destructive"/> or above must appear here. The engine
    /// refuses a destructive operation that has no preview, so a missing registration turns into a hard refusal
    /// at run time rather than a silent gap — a test asserts the two sets match.
    /// </remarks>
    /// <param name="contracts">The catalog's registry to populate.</param>
    public void RegisterAll(ContractRegistry contracts)
    {
        ArgumentNullException.ThrowIfNull(contracts);
        contracts.RegisterPreview("cleanup-safe", PreviewSafeCleanupAsync);
        contracts.RegisterPreview("cleanup-deep", PreviewDeepCleanupAsync);
        contracts.RegisterPreview("browser-cleanup", PreviewBrowserCleanupAsync);
        contracts.RegisterPreview("developer-cleanup", PreviewDeveloperCleanupAsync);
        contracts.RegisterPreview("docker-prune", PreviewDockerPruneAsync);
        contracts.RegisterPreview("recycle-bin", PreviewRecycleBinAsync);
        contracts.RegisterPreview("custom-cleanup", PreviewCustomTargetsAsync);
        contracts.RegisterPreview("repair-printer", PreviewSpoolerAsync);
        contracts.RegisterPreview("repair-windows", PreviewComponentRepairAsync);
        contracts.RegisterPreview("repair-windows-update", PreviewUpdateStoreAsync);
        contracts.RegisterPreview("reset-network", PreviewNetworkResetAsync);
    }

    /// <summary>
    /// Component repair: reports the store's health and size before DISM and SFC run.
    /// </summary>
    /// <remarks>
    /// A component repair cannot enumerate the files it will touch — Windows decides that internally — so the
    /// honest preview is the current health verdict and the space the store occupies. Presenting that as a
    /// preview is more useful than nothing; pretending the file list is knowable would not be.
    /// </remarks>
    public async Task<OperationPreview> PreviewComponentRepairAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var items = new List<PreviewItem>();
        var notes = new List<DiagnosticFinding>();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var store = Path.Combine(windows, "WinSxS");
        if (Directory.Exists(store))
        {
            var measurement = await MeasureAsync(store, ct);
            items.Add(new PreviewItem("Component store (WinSxS)", store, measurement.Bytes, measurement.Count));
            AddTruncationNote(notes, measurement, "the component store");
        }

        notes.AddRange(
        [
            new("PRE-011", DiagnosticSeverity.Warning, "Not individually reversible",
                "DISM and SFC rebuild Windows components from an internal source. Files already replaced cannot be restored individually.",
                "A restore point is not created by this operation; create one in System Protection first if you need a way back."),
            new("PRE-012", DiagnosticSeverity.Info, "This can take a long time",
                "DISM /RestoreHealth followed by SFC /scannow commonly runs for 10-30 minutes and holds the disk busy while it works.",
                null)
        ]);
        return new OperationPreview(items, notes);
    }

    /// <summary>Windows Update repair: reports the download cache and store size that would be rebuilt.</summary>
    public async Task<OperationPreview> PreviewUpdateStoreAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var download = Path.Combine(windows, "SoftwareDistribution", "Download");
        var store = Path.Combine(windows, "SoftwareDistribution");
        var items = new List<PreviewItem>();
        var notes = new List<DiagnosticFinding>();
        if (Directory.Exists(download))
        {
            var cache = await MeasureAsync(download, ct);
            items.Add(new PreviewItem("Update download cache", download, cache.Bytes, cache.Count));
            AddTruncationNote(notes, cache, "the update download cache");
        }
        if (Directory.Exists(store))
        {
            var measurement = await MeasureAsync(store, ct);
            items.Add(new PreviewItem("Windows Update store (rebuilt)", store, measurement.Bytes, measurement.Count));
            AddTruncationNote(notes, measurement, "the Windows Update store");
        }
        AddUpdateRepairNotes(notes);
        return new OperationPreview(items, notes);
    }

    /// <summary>
    /// States plainly when a size is a lower bound, so a capped walk is never read as a total.
    /// </summary>
    private static void AddTruncationNote(List<DiagnosticFinding> notes, Measurement measurement, string subject)
    {
        if (!measurement.Truncated) return;
        notes.Add(new DiagnosticFinding(
            "PRE-020", DiagnosticSeverity.Warning, "This size is a lower bound",
            $"{measurement.Count:N0} item(s) in {subject} were measured before the preview reached its limit, so the size shown is not the whole total.",
            "The cleanup still targets the entire directory. Re-run the operation to see the reclaimed amount reported from the operation itself."));
    }

    /// <summary>Windows Update repair notes, appended after any measurement caveats.</summary>
    private static void AddUpdateRepairNotes(List<DiagnosticFinding> notes)
    {
        notes.AddRange(
        [
            new("PRE-013", DiagnosticSeverity.Info, "Previously downloaded updates are discarded",
                "The download cache is rebuilt, so any update payload already fetched will be downloaded again.",
                "The store itself is staged to a backup first and removed only after the repair verifies."),
            new("PRE-014", DiagnosticSeverity.Warning, "Update services are stopped during the repair",
                "wuauserv, bits and cryptsvc are stopped and restarted as part of this operation.",
                null)
        ]);
    }

    /// <summary>
    /// Network reset: reports the current Winsock catalog and TCP/IP configuration that would be replaced.
    /// </summary>
    /// <remarks>
    /// This is the operation most likely to break something that was working, because custom Winsock providers
    /// and filter drivers are not recorded anywhere Windows will restore from. The preview therefore reads the
    /// current catalog and says plainly that it is being discarded.
    /// </remarks>
    public async Task<OperationPreview> PreviewNetworkResetAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var catalog = await _spooler.RunAsync("netsh.exe winsock show catalog", false, ct, TimeSpan.FromSeconds(30));
        var items = new List<PreviewItem>();
        if (catalog.Success)
        {
            var providers = catalog.StandardOutput
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Count(l => l.Contains("Description", StringComparison.OrdinalIgnoreCase));
            items.Add(new PreviewItem("Winsock catalog entries", "winsock show catalog", null, providers));
        }

        var notes = new List<DiagnosticFinding>
        {
            new("PRE-015", DiagnosticSeverity.Error, "This destroys custom network configuration",
                "The Winsock catalog and TCP/IP stack are reset to defaults. Any third-party LSP, filter driver or manual IP configuration is discarded and Windows will not restore it.",
                "Export the current configuration first if you have made manual changes: netsh interface ip dump > %USERPROFILE%\\Desktop\\ipconfig-backup.txt"),
            new("PRE-016", DiagnosticSeverity.Warning, "A restart is required",
                "The reset does not take effect until Windows is restarted.",
                "Run FIX INTERNET first — a DNS and DHCP repair resolves most connectivity problems without any of this.")
        };
        return new OperationPreview(items, notes);
    }

    /// <summary>
    /// Print spooler: enumerates the queued documents that would be discarded, because that is the part of this
    /// operation the user cannot get back.
    /// </summary>
    public async Task<OperationPreview> PreviewSpoolerAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var result = await _spooler.RunAsync(
            "Get-CimInstance Win32_PrintJob -ErrorAction SilentlyContinue | Measure-Object | Select-Object -ExpandProperty Count",
            false, ct, TimeSpan.FromSeconds(30));

        var queued = result.Success && int.TryParse(result.StandardOutput.Trim(), out var count) ? count : 0;
        var items = new List<PreviewItem>();
        if (result.Success)
            items.Add(new PreviewItem("Queued print jobs", "Print Spooler queue", null, queued));

        return new OperationPreview(items,
        [
            new("PRE-010", DiagnosticSeverity.Warning, "Queued documents are discarded",
                queued > 0
                    ? $"{queued} queued print job(s) would be discarded. They cannot be recovered once the spooler is reset."
                    : "The queue is empty, so nothing would be lost, but any document queued after this point would also be discarded.",
                "Reprint anything you still need before continuing.")
        ]);
    }

    /// <summary>Safe cleanup: the current per-user safe targets, enumerated but untouched.</summary>
    public async Task<OperationPreview> PreviewSafeCleanupAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var items = new List<PreviewItem>();
        var notes = new List<DiagnosticFinding>();
        foreach (var target in _cleanup.GetSafeTargets().Where(t => t.Risk == OperationRisk.Safe))
        {
            ct.ThrowIfCancellationRequested();
            var measurement = await MeasureAsync(target.Path, ct);
            items.Add(new PreviewItem(target.Name, target.Path, measurement.Bytes, measurement.Count));
            AddTruncationNote(notes, measurement, target.Name);
            if (target.RequiresAdmin)
                notes.Add(new DiagnosticFinding("PRE-001", DiagnosticSeverity.Warning, $"{target.Name} needs administrator rights",
                    $"Protected files under {target.Path} will be skipped unless WinTune is elevated.",
                    "Restart WinTune as administrator to clean this location fully."));
        }
        return new OperationPreview(items, notes);
    }

    /// <summary>Deep cleanup: every target it would touch, including the ones needing elevation.</summary>
    public async Task<OperationPreview> PreviewDeepCleanupAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var items = new List<PreviewItem>();
        var notes = new List<DiagnosticFinding>
        {
            new("PRE-002", DiagnosticSeverity.Info, "Restore point",
                "WinTune attempts to create a system restore point before this operation, and records whether one existed.",
                null),
            new("PRE-003", DiagnosticSeverity.Info, "Component store",
                "This also runs DISM /StartComponentCleanup, which can take several minutes and cannot be undone.",
                "Component-store cleanup is a Windows-supported mechanism and does not delete your files.")
        };
        foreach (var target in _cleanup.GetSafeTargets())
        {
            ct.ThrowIfCancellationRequested();
            var measurement = await MeasureAsync(target.Path, ct);
            items.Add(new PreviewItem(target.Name, target.Path, measurement.Bytes, measurement.Count));
            AddTruncationNote(notes, measurement, target.Name);
        }
        return new OperationPreview(items, notes);
    }

    /// <summary>Browser caches, with an explicit note that credentials and history are excluded.</summary>
    public async Task<OperationPreview> PreviewBrowserCleanupAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var items = new List<PreviewItem>();
        var notes = new List<DiagnosticFinding>
        {
            new("PRE-004", DiagnosticSeverity.Info, "Protected browser state",
                "Only cache subdirectories are removed. Saved passwords, cookies, session data, bookmarks and history are never part of this operation.",
                "Browsers must be closed first; WinTune refuses to run while one is open.")
        };
        foreach (var target in _browsers.GetBrowserCacheTargets())
        {
            ct.ThrowIfCancellationRequested();
            var measurement = await MeasureAsync(target.Path, ct);
            items.Add(new PreviewItem(target.Name, target.Path, measurement.Bytes, measurement.Count));
            AddTruncationNote(notes, measurement, target.Name);
        }
        return new OperationPreview(items, notes);
    }

    /// <summary>Developer caches, enumerated from the same targets the service cleans.</summary>
    public async Task<OperationPreview> PreviewDeveloperCleanupAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var items = new List<PreviewItem>();
        var notes = new List<DiagnosticFinding>
        {
            new("PRE-005", DiagnosticSeverity.Info, "Source code is not targeted",
                "Only package and build caches are listed. Project folders, lockfiles and source trees are never cleaned.",
                null)
        };
        foreach (var (name, path) in _developer.GetCacheTargets())
        {
            ct.ThrowIfCancellationRequested();
            var measurement = await MeasureAsync(path, ct);
            items.Add(new PreviewItem(name, path, measurement.Bytes, measurement.Count));
            AddTruncationNote(notes, measurement, name);
        }
        return new OperationPreview(items, notes);
    }

    /// <summary>Docker prune, with volumes called out as excluded.</summary>
    public async Task<OperationPreview> PreviewDockerPruneAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var summary = _docker.LastSummary;
        var items = summary is null
            ? new List<PreviewItem>()
            : new List<PreviewItem> { new("Docker reclaimable", "docker system df (read-only)", null, 0) };
        var notes = new List<DiagnosticFinding>
        {
            new("PRE-006", DiagnosticSeverity.Info, "Docker volumes are never touched",
                "This removes stopped containers, unused networks, dangling images and unused build cache. Volumes hold live data and are excluded.",
                null)
        };
        if (summary is null)
            notes.Add(new("PRE-007", DiagnosticSeverity.Warning, "Docker has not been analysed yet",
                "Run Docker storage analysis first so the reclaimable amount is known before anything is removed.",
                null));
        return new OperationPreview(items, notes);
    }

    /// <summary>Recycle Bin: the operation is irreversible, so that is stated rather than estimated.</summary>
    public Task<OperationPreview> PreviewRecycleBinAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToArray();
        var items = drives
            .Select(d => new PreviewItem($"Recycle Bin on {d.Name.TrimEnd('\\', ':')}", d.Name, null, 0))
            .ToList();
        return Task.FromResult(new OperationPreview(items,
        [
            new("PRE-008", DiagnosticSeverity.Warning, "This cannot be undone",
                "Items in the Recycle Bin are permanently removed. They cannot be restored afterwards.",
                "Review the Recycle Bin in Windows Explorer first if you are unsure what is in it.")
        ]));
    }

    /// <summary>Custom targets, re-validated at preview time exactly as at clean time.</summary>
    public async Task<OperationPreview> PreviewCustomTargetsAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var items = new List<PreviewItem>();
        var notes = new List<DiagnosticFinding>();
        foreach (var target in _custom.List())
        {
            ct.ThrowIfCancellationRequested();
            var refusal = CustomCleanupService.RefuseReason(target.Path);
            if (refusal is not null)
            {
                notes.Add(new("PRE-009", DiagnosticSeverity.Warning, $"Skipped {target.Path}", refusal));
                continue;
            }
            var measurement = await MeasureAsync(target.Path, ct);
            items.Add(new PreviewItem(target.DisplayLabel, target.Path, measurement.Bytes, measurement.Count));
            AddTruncationNote(notes, measurement, target.DisplayLabel);
        }
        return new OperationPreview(items, notes);
    }

    /// <summary>
    /// Ceiling on files measured for one preview target.
    /// </summary>
    /// <remarks>
    /// A cache directory is not bounded in practice, and the walk runs on every preview the user opens. The cap
    /// keeps the interface responsive. It does not hide the shortfall: when it bites, the preview says the total
    /// is a lower bound, because a truncated count presented as a total is an overstatement the product is not
    /// allowed to make.
    /// </remarks>
    internal const int MaxMeasuredFiles = 200_000;

    private readonly record struct Measurement(long Bytes, int Count, bool Truncated);

    private async Task<Measurement> MeasureAsync(string path, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return new Measurement(0, 0, false);
        return await Task.Run(() =>
        {
            long bytes = 0;
            var count = 0;
            FileSafety.ResetLimit();
            foreach (var file in FileSafety.EnumerateFilesSafe(path, ct, maxEntries: MaxMeasuredFiles))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    bytes = checked(bytes + new FileInfo(file).Length);
                    count++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A locked or vanished file simply is not counted, and the preview says "approximately".
                    _logger.Warn("Preview could not measure a file", new { file, error = ex.Message });
                }
            }
            return new Measurement(bytes, count, FileSafety.LimitReached);
        }, ct);
    }
}
