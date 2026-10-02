using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class DeveloperCleanupService
{
    private readonly JsonlLogger _logger;

    public DeveloperCleanupService(JsonlLogger logger) => _logger = logger;

    public IReadOnlyList<(string Name, string Path)> GetCacheTargets()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roam = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var targets = new List<(string, string)>
        {
            ("npm cache", Path.Combine(local, "npm-cache")),
            ("pnpm store", Path.Combine(local, "pnpm", "store")),
            ("Yarn cache", Path.Combine(local, "Yarn", "Cache")),
            ("NuGet cache", Path.Combine(local, "NuGet", "v3-cache")),
            ("NuGet http cache", Path.Combine(local, "NuGet", "http-cache")),
            ("pip cache", Path.Combine(local, "pip", "Cache")),
            ("Gradle cache", Path.Combine(home, ".gradle", "caches")),
            ("Cargo registry cache", Path.Combine(home, ".cargo", "registry", "cache")),
            ("Go build cache", Path.Combine(local, "go-build")),
            ("VS Code cache", Path.Combine(roam, "Code", "Cache")),
            ("VS Code CachedData", Path.Combine(roam, "Code", "CachedData")),
            ("Cursor cache", Path.Combine(roam, "Cursor", "Cache"))
        };

        var jetBrainsRoot = Path.Combine(local, "JetBrains");
        if (Directory.Exists(jetBrainsRoot))
        {
            try
            {
                foreach (var productDir in Directory.EnumerateDirectories(jetBrainsRoot))
                {
                    var productName = Path.GetFileName(productDir);
                    foreach (var cacheSub in new[] { "caches", "compile-server", "log" })
                    {
                        var targetPath = Path.Combine(productDir, cacheSub);
                        if (Directory.Exists(targetPath))
                            targets.Add(($"JetBrains {productName} {cacheSub}", targetPath));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Warn("Failed to enumerate JetBrains directories", new { error = ex.Message });
            }
        }

        return targets.Where(t => Directory.Exists(t.Item2)).ToList();
    }

    public async Task<OperationResult> AnalyzeAsync(OperationContext ctx, CancellationToken ct = default)
    {
        long total = 0;
        foreach (var (name, path) in GetCacheTargets())
        {
            ct.ThrowIfCancellationRequested();
            var size = await Task.Run(() => FileSafety.CalculateSize(path, ct), ct);
            total += size;
            ctx.Log(DiagnosticSeverity.Info, $"{name}: {CleanupService.FormatBytes(size)}");
        }
        ctx.Find(total > 0 ? DiagnosticSeverity.Info : DiagnosticSeverity.Success,
            "Developer cache space",
            $"Potentially reclaimable developer cache space: {CleanupService.FormatBytes(total)}.",
            "Review caches before deletion. Source folders and project dependencies are not deleted by this operation.");
        await Task.CompletedTask;
        return ctx.Complete(OperationResultKind.Information, $"Developer cache analysis completed: {CleanupService.FormatBytes(total)} observed.");
    }

    public async Task<OperationResult> CleanCachesAsync(OperationContext ctx, CancellationToken ct = default)
    {
        long reclaimed = 0;
        foreach (var (name, path) in GetCacheTargets())
        {
            ct.ThrowIfCancellationRequested();
            ctx.Log(DiagnosticSeverity.Info, $"Cleaning developer cache: {name}");
            var amount = await Task.Run(() => FileSafety.DeleteFilesUnder(
                path,
                predicate: IsSafeCacheFile,
                onDeleted: file => _logger.Info("Developer cache file deleted", new { name, file }),
                onError: error => ctx.Log(DiagnosticSeverity.Warning, error),
                ct), ct);
            reclaimed += amount;
            ctx.Log(DiagnosticSeverity.Success, $"{name}: reclaimed {CleanupService.FormatBytes(amount)}");
        }
        return ctx.Complete(reclaimed > 0 ? OperationResultKind.Completed : OperationResultKind.Information,
            $"Developer cache cleanup completed. Reclaimed approximately {CleanupService.FormatBytes(reclaimed)}.");
    }

    private static bool IsSafeCacheFile(string file)
    {
        var extension = Path.GetExtension(file).ToLowerInvariant();
        return extension is not ".exe" and not ".dll" and not ".sys";
    }
}
