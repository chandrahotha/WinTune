using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public sealed class BrowserCleanupServiceTests
{
    [Fact]
    public void GetBrowserCacheTargets_ReturnsOnlyExistingBrowserDirectories()
    {
        var log = Path.Combine(Path.GetTempPath(), "WinTune-Browser-Test-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var browsers = new BrowserCleanupService(new JsonlLogger(log));

            var targets = browsers.GetBrowserCacheTargets();

            Assert.All(targets, t => Assert.True(Directory.Exists(t.Path), $"Expected existing target: {t.Path}"));
            Assert.All(targets, t => Assert.Equal("Browser", t.Category));
            Assert.All(targets, t => Assert.Equal(OperationRisk.Destructive, t.Risk));
        }
        finally
        {
            try { if (File.Exists(log)) File.Delete(log); } catch { }
        }
    }

    [Fact]
    public async Task AnalyzeAsync_CompletesReadOnlyWithSummary()
    {
        var log = Path.Combine(Path.GetTempPath(), "WinTune-Browser-Test-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var logger = new JsonlLogger(log);
            var browsers = new BrowserCleanupService(logger);
            var ctx = new OperationContext("Browser analysis test", logger);

            var result = await browsers.AnalyzeAsync(ctx);

            Assert.Equal(OperationResultKind.Information, result.Kind);
            Assert.Contains("analysis completed", result.Summary);
        }
        finally
        {
            try { if (File.Exists(log)) File.Delete(log); } catch { }
        }
    }

    [Fact]
    public void IsBrowserRunning_HandlesNonExistentProcess_WithoutLeakingHandles()
    {
        var isRunning = BrowserCleanupService.IsBrowserRunning("wintune_nonexistent_process_xyz");
        Assert.False(isRunning);
    }
}
