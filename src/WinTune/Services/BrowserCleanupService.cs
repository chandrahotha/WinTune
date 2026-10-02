using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class BrowserCleanupService
{
    private readonly JsonlLogger _logger;
    public BrowserCleanupService(JsonlLogger logger) => _logger = logger;

    public IReadOnlyList<CleanupTarget> GetBrowserCacheTargets()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var targets = new List<CleanupTarget>
        {
            new CleanupTarget("EDGE_CACHE", "Browser", "Microsoft Edge cache", Path.Combine(local, "Microsoft", "Edge", "User Data"), OperationRisk.Destructive, "Browser cache only; browser-specific selection is performed below."),
            new CleanupTarget("CHROME_CACHE", "Browser", "Google Chrome cache", Path.Combine(local, "Google", "Chrome", "User Data"), OperationRisk.Destructive, "Browser cache only; profiles are discovered and protected state is not deleted."),
            new CleanupTarget("BRAVE_CACHE", "Browser", "Brave cache", Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"), OperationRisk.Destructive, "Browser cache only."),
            new CleanupTarget("FIREFOX_CACHE", "Browser", "Firefox cache", Path.Combine(local, "Mozilla", "Firefox", "Profiles"), OperationRisk.Destructive, "Firefox cache files only.")
        };
        return targets.Where(x => Directory.Exists(x.Path)).ToArray();
    }

    public async Task<OperationResult> AnalyzeAsync(OperationContext ctx, CancellationToken ct = default)
    {
        long total = 0;
        foreach (var target in GetBrowserCacheTargets())
        {
            ct.ThrowIfCancellationRequested();
            var size = await Task.Run(() => GetKnownCacheSize(target.Path, target.Id, ct), ct);
            total += size;
            ctx.Log(DiagnosticSeverity.Info, $"{target.Name}: {CleanupService.FormatBytes(size)} cache candidates");
        }
        ctx.Find(total > 0 ? DiagnosticSeverity.Info : DiagnosticSeverity.Success, "Browser cache", $"Known browser cache candidates total approximately {CleanupService.FormatBytes(total)}.", "Close browsers before cleaning. Cookies, passwords and history are never part of the safe browser-cache operation.");
        await Task.CompletedTask;
        return ctx.Complete(OperationResultKind.Information, $"Browser cache analysis completed: {CleanupService.FormatBytes(total)} candidates.");
    }

    public async Task<OperationResult> CleanCacheAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var active = new[] { "msedge", "chrome", "brave", "firefox" }.Where(IsBrowserRunning).ToArray();
        if (active.Length > 0)
        {
            ctx.Find(DiagnosticSeverity.Warning, "Browsers are running", string.Join(", ", active), "Close the browsers and retry. WinTune will not forcibly terminate them.");
            return ctx.Complete(OperationResultKind.UserActionRequired, "Browser cleanup was not run because a browser is open.");
        }

        long reclaimed = 0;
        foreach (var target in GetBrowserCacheTargets())
        {
            ct.ThrowIfCancellationRequested();
            var before = await Task.Run(() => GetKnownCacheSize(target.Path, target.Id, ct), ct);
            var amount = 0L;
            foreach (var cache in DiscoverCacheDirectories(target.Path, target.Id))
            {
                amount += await Task.Run(() => FileSafety.DeleteFilesUnder(cache, onError: error => ctx.Log(DiagnosticSeverity.Warning, error), ct: ct), ct);
            }
            reclaimed += amount;
            ctx.Log(DiagnosticSeverity.Success, $"{target.Name}: reclaimed {CleanupService.FormatBytes(amount)} (estimated before {CleanupService.FormatBytes(before)}).");
        }
        _logger.Info("Browser cache cleanup completed", new { reclaimed });
        return ctx.Complete(reclaimed > 0 ? OperationResultKind.Completed : OperationResultKind.Information, $"Browser cache cleanup completed. Reclaimed approximately {CleanupService.FormatBytes(reclaimed)}.");
    }

    private static IEnumerable<string> DiscoverCacheDirectories(string root, string id)
    {
        if (id == "FIREFOX_CACHE")
        {
            foreach (var profile in Directory.EnumerateDirectories(root))
            {
                var cache2 = Path.Combine(profile, "cache2");
                if (Directory.Exists(cache2)) yield return cache2;
            }
            yield break;
        }

        var profiles = Directory.EnumerateDirectories(root).Where(d =>
            Path.GetFileName(d).Equals("Default", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(d).StartsWith("Profile ", StringComparison.OrdinalIgnoreCase));
        foreach (var profile in profiles)
        {
            foreach (var name in new[] { "Cache", "Code Cache", "GPUCache", "DawnCache", "GrShaderCache" })
            {
                var cache = Path.Combine(profile, name);
                if (Directory.Exists(cache)) yield return cache;
            }
        }
    }

    private static long GetKnownCacheSize(string root, string id, CancellationToken ct)
    {
        long total = 0;
        foreach (var cache in DiscoverCacheDirectories(root, id)) total += FileSafety.CalculateSize(cache, ct);
        return total;
    }

    internal static bool IsBrowserRunning(string processName)
    {
        var processes = System.Diagnostics.Process.GetProcessesByName(processName);
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var p in processes)
            {
                p.Dispose();
            }
        }
    }
}
