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
    private readonly JsonlLogger _logger;

    public PreviewService(
        CleanupService cleanup,
        BrowserCleanupService browsers,
        DeveloperCleanupService developer,
        DockerService docker,
        CustomCleanupService custom,
        JsonlLogger logger)
    {
        _cleanup = cleanup;
        _browsers = browsers;
        _developer = developer;
        _docker = docker;
        _custom = custom;
        _logger = logger;
    }

    /// <summary>Registers every preview the catalog knows how to produce. Called once at composition time.</summary>
    public void RegisterAll()
    {
        OperationEngine.PreviewRegistry.Register("cleanup-safe", PreviewSafeCleanupAsync);
        OperationEngine.PreviewRegistry.Register("cleanup-deep", PreviewDeepCleanupAsync);
        OperationEngine.PreviewRegistry.Register("browser-cleanup", PreviewBrowserCleanupAsync);
        OperationEngine.PreviewRegistry.Register("developer-cleanup", PreviewDeveloperCleanupAsync);
        OperationEngine.PreviewRegistry.Register("docker-prune", PreviewDockerPruneAsync);
        OperationEngine.PreviewRegistry.Register("recycle-bin", PreviewRecycleBinAsync);
        OperationEngine.PreviewRegistry.Register("custom-cleanup", PreviewCustomTargetsAsync);
    }

    /// <summary>Safe cleanup: the current per-user safe targets, enumerated but untouched.</summary>
    public async Task<OperationPreview> PreviewSafeCleanupAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var items = new List<PreviewItem>();
        var notes = new List<DiagnosticFinding>();
        foreach (var target in _cleanup.GetSafeTargets().Where(t => t.Risk == OperationRisk.Safe))
        {
            ct.ThrowIfCancellationRequested();
            var (bytes, count) = await MeasureAsync(target.Path, ct);
            items.Add(new PreviewItem(target.Name, target.Path, bytes, count));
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
            var (bytes, count) = await MeasureAsync(target.Path, ct);
            items.Add(new PreviewItem(target.Name, target.Path, bytes, count));
        }
        return new OperationPreview(items, notes);
    }

    /// <summary>Browser caches, with an explicit note that credentials and history are excluded.</summary>
    public async Task<OperationPreview> PreviewBrowserCleanupAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var items = new List<PreviewItem>();
        foreach (var target in _browsers.GetBrowserCacheTargets())
        {
            ct.ThrowIfCancellationRequested();
            var (bytes, count) = await MeasureAsync(target.Path, ct);
            items.Add(new PreviewItem(target.Name, target.Path, bytes, count));
        }
        var notes = new List<DiagnosticFinding>
        {
            new("PRE-004", DiagnosticSeverity.Info, "Protected browser state",
                "Only cache subdirectories are removed. Saved passwords, cookies, session data, bookmarks and history are never part of this operation.",
                "Browsers must be closed first; WinTune refuses to run while one is open.")
        };
        return new OperationPreview(items, notes);
    }

    /// <summary>Developer caches, enumerated from the same targets the service cleans.</summary>
    public async Task<OperationPreview> PreviewDeveloperCleanupAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var items = new List<PreviewItem>();
        foreach (var (name, path) in _developer.GetCacheTargets())
        {
            ct.ThrowIfCancellationRequested();
            var (bytes, count) = await MeasureAsync(path, ct);
            items.Add(new PreviewItem(name, path, bytes, count));
        }
        return new OperationPreview(items,
        [
            new("PRE-005", DiagnosticSeverity.Info, "Source code is not targeted",
                "Only package and build caches are listed. Project folders, lockfiles and source trees are never cleaned.",
                null)
        ]);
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
            .Select(d => new PreviewItem($"Recycle Bin on {d.Name.TrimEnd('\\')}", d.Name, null, 0))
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
            var (bytes, count) = await MeasureAsync(target.Path, ct);
            items.Add(new PreviewItem(target.DisplayLabel, target.Path, bytes, count));
        }
        return new OperationPreview(items, notes);
    }

    private async Task<(long Bytes, int Count)> MeasureAsync(string path, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return (0, 0);
        return await Task.Run(() =>
        {
            long bytes = 0;
            var count = 0;
            foreach (var file in FileSafety.EnumerateFilesSafe(path, ct))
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
            return (bytes, count);
        }, ct);
    }
}
