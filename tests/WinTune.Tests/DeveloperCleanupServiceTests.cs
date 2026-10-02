using WinTune.Infrastructure;
using WinTune.Services;

namespace WinTune.Tests;

public sealed class DeveloperCleanupServiceTests
{
    [Fact]
    public void CacheTargets_DoNotIncludeMavenRepository()
    {
        var logger = new JsonlLogger(Path.Combine(Path.GetTempPath(), $"wintune-test-dev-{Guid.NewGuid():N}.jsonl"));
        var service = new DeveloperCleanupService(logger);

        var targets = service.GetCacheTargets();
        Assert.DoesNotContain(targets, t => t.Path.Contains(@".m2\", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CacheTargets_StillIncludeGradleAndCargoCaches()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var gradle = Path.Combine(home, ".gradle", "caches");
        var cargo = Path.Combine(home, ".cargo", "registry", "cache");
        Directory.CreateDirectory(gradle);
        Directory.CreateDirectory(cargo);
        try
        {
            var logger = new JsonlLogger(Path.Combine(Path.GetTempPath(), $"wintune-test-dev2-{Guid.NewGuid():N}.jsonl"));
            var service = new DeveloperCleanupService(logger);
            var targets = service.GetCacheTargets();
            Assert.Contains(targets, t => string.Equals(t.Path, gradle, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(targets, t => string.Equals(t.Path, cargo, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { Directory.Delete(gradle, true); } catch { }
            try { Directory.Delete(cargo, true); } catch { }
        }
    }

    [Fact]
    public void CacheTargets_JetBrainsTargetsOnlyCachesCompileServerAndLog()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var testProductDir = Path.Combine(local, "JetBrains", "WinTuneTestIdea" + Guid.NewGuid().ToString("N"));
        var cachesDir = Path.Combine(testProductDir, "caches");
        var compileDir = Path.Combine(testProductDir, "compile-server");
        var logDir = Path.Combine(testProductDir, "log");
        var configDir = Path.Combine(testProductDir, "config");
        var pluginsDir = Path.Combine(testProductDir, "plugins");

        Directory.CreateDirectory(cachesDir);
        Directory.CreateDirectory(compileDir);
        Directory.CreateDirectory(logDir);
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(pluginsDir);

        try
        {
            var logger = new JsonlLogger(Path.Combine(Path.GetTempPath(), $"wintune-test-jb-{Guid.NewGuid():N}.jsonl"));
            var service = new DeveloperCleanupService(logger);
            var targets = service.GetCacheTargets();

            // Must include safe cache directories
            Assert.Contains(targets, t => string.Equals(t.Path, cachesDir, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(targets, t => string.Equals(t.Path, compileDir, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(targets, t => string.Equals(t.Path, logDir, StringComparison.OrdinalIgnoreCase));

            // Must NEVER include config or plugins
            Assert.DoesNotContain(targets, t => string.Equals(t.Path, configDir, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(targets, t => string.Equals(t.Path, pluginsDir, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(targets, t => string.Equals(t.Path, testProductDir, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { Directory.Delete(testProductDir, true); } catch { }
        }
    }
}
