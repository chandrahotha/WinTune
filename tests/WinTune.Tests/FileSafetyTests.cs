using WinTune.Infrastructure;

namespace WinTune.Tests;

public class FileSafetyTests
{
    [Fact]
    public void IsPathWithin_RejectsSiblingPrefix()
    {
        var root = Path.Combine(Path.GetTempPath(), "WinTune-TestRoot");
        var sibling = Path.Combine(Path.GetTempPath(), "WinTune-TestRoot2", "x.txt");
        Assert.False(FileSafety.IsPathWithin(sibling, root));
    }

    [Fact]
    public void IsPathWithin_AllowsChild()
    {
        var root = Path.Combine(Path.GetTempPath(), "WinTune-TestRoot");
        var child = Path.Combine(root, "child", "x.txt");
        Assert.True(FileSafety.IsPathWithin(child, root));
    }

    [Fact]
    public void IsProtectedPath_BlocksWindowsRootAndSystemStores()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.True(FileSafety.IsProtectedPath(Path.Combine(windows, "explorer.exe")));
        Assert.True(FileSafety.IsProtectedPath(Path.Combine(windows, "WinSxS", "manifest.cat")));
        Assert.True(FileSafety.IsProtectedPath(Path.Combine(Environment.SystemDirectory, "drivers", "x.sys")));
    }

    [Fact]
    public void IsProtectedPath_AllowsRebuildableWindowsCaches()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.False(FileSafety.IsProtectedPath(Path.Combine(windows, "Temp", "junk.tmp")));
        Assert.False(FileSafety.IsProtectedPath(Path.Combine(windows, "SoftwareDistribution", "Download", "package.zip")));
    }

    [Fact]
    public void IsProtectedPath_BlocksProgramFilesAndProgramData()
    {
        Assert.True(FileSafety.IsProtectedPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SomeApp", "cache.bin")));
        Assert.True(FileSafety.IsProtectedPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SomeApp", "cache.bin")));
    }

    [Fact]
    public void IsProtectedPath_BlocksBothProgramFilesViews()
    {
        Assert.True(FileSafety.IsProtectedPath(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SomeApp", "cache.bin")));

        var x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(x86))
            Assert.True(FileSafety.IsProtectedPath(Path.Combine(x86, "SomeApp", "cache.bin")));
    }

    [Fact]
    public void IsProtectedPath_BlocksUserDataFolders()
    {
        Assert.True(FileSafety.IsProtectedPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "photo.jpg")));
        Assert.True(FileSafety.IsProtectedPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "notes.txt")));
    }

    [Fact]
    public void IsProtectedPath_AllowsKnownCacheTargets()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.False(FileSafety.IsProtectedPath(Path.Combine(local, "Temp", "junk.tmp")));
        Assert.False(FileSafety.IsProtectedPath(Path.Combine(local, "NuGet", "v3-cache", "package.nupkg")));
        Assert.False(FileSafety.IsProtectedPath(Path.Combine(local, "JetBrains", "Rider2025.1", "caches", "index")));
        Assert.False(FileSafety.IsProtectedPath(Path.Combine(home, ".gradle", "caches", "modules", "x.jar")));
        Assert.False(FileSafety.IsProtectedPath(Path.Combine(home, ".cargo", "registry", "cache", "x.crate")));
    }

    [Fact]
    public void IsProtectedPath_FailsClosedOnMalformedPath()
    {
        Assert.True(FileSafety.IsProtectedPath("C:\a\0b"));
    }

    [Fact]
    public void DeleteFilesUnder_RemovesNowEmptyDirectories()
    {
        var temp = Path.Combine(Path.GetTempPath(), "WinTune-FS-" + Guid.NewGuid().ToString("N"));
        try
        {
            var root = Path.Combine(temp, "root");
            var inner = Path.Combine(root, "a", "b");
            Directory.CreateDirectory(inner);
            var file = Path.Combine(inner, "junk.tmp");
            File.WriteAllText(file, "x");

            var errors = new List<string>();
            FileSafety.DeleteFilesUnder(root, onError: errors.Add);

            Assert.False(File.Exists(file));
            Assert.True(Directory.Exists(root));
            Assert.False(Directory.Exists(inner));
            Assert.True(errors.Count == 0, string.Join("\n", errors));
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    [Fact]
    public void DeleteFilesUnder_DoesNotDescendThroughJunctions()
    {
        var temp = Path.Combine(Path.GetTempPath(), "WinTune-FS-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(temp, "root");
        var external = Path.Combine(temp, "external");
        var link = Path.Combine(root, "link");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(external);
        var externalFile = Path.Combine(external, "keep.txt");
        File.WriteAllText(externalFile, "keep");
        CreateJunction(link, external);
        try
        {
            var inside = Path.Combine(root, "junk.tmp");
            File.WriteAllText(inside, "x");

            var errors = new List<string>();
            FileSafety.DeleteFilesUnder(root, onError: errors.Add);

            Assert.False(File.Exists(inside));
            Assert.True(File.Exists(externalFile), "File behind a junction must never be deleted.");
            Assert.True(errors.Count == 0, string.Join("\n", errors));
        }
        finally
        {
            try { if (Directory.Exists(link)) Directory.Delete(link); } catch { }
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    [Fact]
    public void DeleteFilesUnder_DoesNotFollowAParentReplacedByAJunctionAfterEnumeration()
    {
        var temp = Path.Combine(Path.GetTempPath(), "WinTune-FS-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(temp, "root");
        var sub = Path.Combine(root, "sub");
        var external = Path.Combine(temp, "external");
        var enumerated = Path.Combine(sub, "junk.tmp");
        var keep = Path.Combine(external, "junk.tmp");
        try
        {
            Directory.CreateDirectory(sub);
            Directory.CreateDirectory(external);
            File.WriteAllText(enumerated, "x");
            File.WriteAllText(keep, "keep");

            var swapped = false;
            var errors = new List<string>();
            FileSafety.DeleteFilesUnder(root, predicate: _ =>
            {
                if (!swapped)
                {
                    // The file was already yielded by the walk. Replace its parent with a junction before the
                    // delete re-checks it, which is exactly the window the second check exists to close.
                    swapped = true;
                    Directory.Delete(sub, true);
                    CreateJunction(sub, external);
                }
                return true;
            }, onError: errors.Add);

            Assert.True(File.Exists(keep), "A file reached through a junction planted after enumeration must not be deleted.");
            Assert.Contains(errors, e => e.Contains("reparse", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { if (Directory.Exists(sub)) Directory.Delete(sub); } catch { }
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    [Fact]
    public void IsApprovedCleanupRoot_AllowsTempAndKnownCacheRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roam = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.True(FileSafety.IsApprovedCleanupRoot(Path.GetTempPath()));
        Assert.True(FileSafety.IsApprovedCleanupRoot(Path.Combine(Path.GetTempPath(), "WinTune-FS", "root")));
        Assert.True(FileSafety.IsApprovedCleanupRoot(Path.Combine(local, "NuGet", "v3-cache")));
        Assert.True(FileSafety.IsApprovedCleanupRoot(Path.Combine(local, "JetBrains", "Rider2025.1", "caches")));
        Assert.True(FileSafety.IsApprovedCleanupRoot(Path.Combine(local, "Google", "Chrome", "User Data", "Default", "Cache")));
        Assert.True(FileSafety.IsApprovedCleanupRoot(Path.Combine(roam, "Code", "Cache")));
        Assert.True(FileSafety.IsApprovedCleanupRoot(Path.Combine(home, ".gradle", "caches")));
    }

    [Fact]
    public void IsApprovedCleanupRoot_RejectsUserDataAndSystemRoots()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.False(FileSafety.IsApprovedCleanupRoot(documents));
        Assert.False(FileSafety.IsApprovedCleanupRoot(Path.Combine(documents, "photos")));
        Assert.False(FileSafety.IsApprovedCleanupRoot(@"C:\"));
        Assert.False(FileSafety.IsApprovedCleanupRoot(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32")));
        Assert.False(FileSafety.IsApprovedCleanupRoot(Path.Combine(home, "source", "repos", "myproject")));
        Assert.False(FileSafety.IsApprovedCleanupRoot(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SomeApp")));
    }

    [Fact]
    public void DeleteFilesUnder_RefusesRootOutsideTheAllowlist()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        Assert.Throws<InvalidOperationException>(() => FileSafety.DeleteFilesUnder(documents));
    }

    private static void CreateJunction(string link, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = System.Diagnostics.Process.Start(psi)!;
        Assert.True(process.WaitForExit(10_000), "mklink /J did not finish in time.");
        Assert.True(Directory.Exists(link), $"Junction creation failed: {process.StandardError.ReadToEnd()}");
    }

    [Fact]
    public void EnumerateFilesSafe_ThrowsWhenCancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var temp = Path.GetTempPath();
        Assert.Throws<OperationCanceledException>(() =>
        {
            foreach (var _ in FileSafety.EnumerateFilesSafe(temp, cts.Token)) { }
        });
    }

    [Fact]
    public void EnumerateDirectoriesSafe_ThrowsWhenCancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var temp = Path.GetTempPath();
        Assert.Throws<OperationCanceledException>(() =>
        {
            foreach (var _ in FileSafety.EnumerateDirectoriesSafe(temp, cts.Token)) { }
        });
    }

    [Fact]
    public void CalculateSize_ThrowsWhenCancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var temp = Path.GetTempPath();
        Assert.Throws<OperationCanceledException>(() => FileSafety.CalculateSize(temp, cts.Token));
    }
}
