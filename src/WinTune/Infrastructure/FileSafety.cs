using System.Runtime.InteropServices;

namespace WinTune.Infrastructure;

public static class FileSafety
{
    private static readonly string[] ProtectedFileNames =
    [
        "settings.json", "NTUSER.DAT", "NTUSER.DAT.LOG1", "NTUSER.DAT.LOG2",
        // Browser credentials, sessions and history. These are never a cleanup target, even if a custom
        // cleanup root turns out to be a browser profile.
        "Cookies", "Cookies-journal", "Login Data", "Login Data For Account", "Web Data", "Web Data-journal",
        "History", "History-journal", "Bookmarks",
        "places.sqlite", "cookies.sqlite", "logins.json", "key3.db", "key4.db"
    ];
    private static readonly string[] RebuildableWindowsCacheSubPaths = ["Temp", "SoftwareDistribution\\Download", "System32\\spool\\PRINTERS"];
    private static readonly Guid DownloadsKnownFolderId = new("FDD39AD0-238F-46AF-ADB4-6C904C1CF33C");
    private static readonly Lazy<(string[] Roots, string Windows, string[] Caches)> ProtectedRoots = new(() =>
    {
        string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);
        var windows = Folder(Environment.SpecialFolder.Windows);
        var roots = new[]
        {
            Environment.SystemDirectory,
            Folder(Environment.SpecialFolder.SystemX86),
            Folder(Environment.SpecialFolder.CommonProgramFiles),
            Folder(Environment.SpecialFolder.ProgramFiles),
            Folder(Environment.SpecialFolder.ProgramFilesX86),
            Folder(Environment.SpecialFolder.CommonApplicationData),
            Folder(Environment.SpecialFolder.MyDocuments),
            Folder(Environment.SpecialFolder.Desktop),
            GetDownloadsFolder(),
            Folder(Environment.SpecialFolder.MyPictures),
            Folder(Environment.SpecialFolder.MyMusic),
            Folder(Environment.SpecialFolder.MyVideos)
        }
            .Where(r => !string.IsNullOrEmpty(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return (roots, windows, RebuildableWindowsCacheSubPaths.Select(s => Path.Combine(windows, s)).ToArray());
    });

    /// <summary>
    /// Roots where WinTune is allowed to delete files. This allowlist is deliberately explicit: every
    /// entry maps to a cache/temporary location that Windows or the owning application can rebuild.
    /// A path that is not covered here is refused by <see cref="DeleteFilesUnder"/> even if it is
    /// otherwise "unprotected", so a bug or a crafted path can never point cleanup at user documents,
    /// source trees or program directories.
    /// </summary>
    private static readonly Lazy<string[]> ApprovedCleanupRoots = new(() =>
    {
        static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);
        var local = Folder(Environment.SpecialFolder.LocalApplicationData);
        var roam = Folder(Environment.SpecialFolder.ApplicationData);
        var home = Folder(Environment.SpecialFolder.UserProfile);
        var windows = Folder(Environment.SpecialFolder.Windows);
        var roots = new List<string>
        {
            // User temporary data (honours a redirected %TEMP%).
            Path.GetTempPath(),
            Path.Combine(local, "Temp"),
            // Windows-owned, rebuildable caches.
            Path.Combine(windows, "Temp"),
            Path.Combine(windows, "SoftwareDistribution", "Download"),
            Path.Combine(windows, "System32", "spool", "PRINTERS"),
            // Application crash dumps.
            Path.Combine(local, "CrashDumps"),
            // Delivery Optimization cache.
            Path.Combine(local, "Microsoft", "Windows", "DeliveryOptimization", "Cache"),
            // Browser caches (only profile cache subdirectories are ever enumerated by the service).
            Path.Combine(local, "Microsoft", "Edge", "User Data"),
            Path.Combine(local, "Google", "Chrome", "User Data"),
            Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"),
            Path.Combine(local, "Mozilla", "Firefox", "Profiles"),
            // Developer package/build caches.
            Path.Combine(local, "npm-cache"),
            Path.Combine(local, "pnpm"),
            Path.Combine(local, "Yarn"),
            Path.Combine(local, "NuGet"),
            Path.Combine(local, "pip"),
            Path.Combine(local, "go-build"),
            Path.Combine(local, "JetBrains"),
            Path.Combine(roam, "Code"),
            Path.Combine(roam, "Cursor"),
            Path.Combine(home, ".gradle"),
            Path.Combine(home, ".cargo")
        };
        return roots.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    });

    public static bool IsApprovedCleanupRoot(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            return ApprovedCleanupRoots.Value.Any(root => IsPathWithin(full, root));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("IsApprovedCleanupRoot check failed for {0}: {1}", path, ex.Message);
            return false;
        }
    }

    public static bool IsPathWithin(string candidate, string root)
    {
        var c = Normalize(candidate);
        var r = Normalize(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return c.StartsWith(r, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(c.TrimEnd(Path.DirectorySeparatorChar), r.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when a path is inside a known browser profile root.
    /// </summary>
    /// <remarks>
    /// Browser cleanup targets cache subdirectories, but a custom cleanup target could otherwise name the
    /// profile itself and delete credentials, cookies, sessions or history. This check lets the custom-target
    /// validator refuse the whole profile tree while the dedicated browser-cache operation keeps working on its
    /// narrow cache subdirectories.
    /// </remarks>
    public static bool IsBrowserProfilePath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            return BrowserProfileRoots.Value.Any(root => IsPathWithin(full, root));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("IsBrowserProfilePath check failed for {0}: {1}", path, ex.Message);
            return true;
        }
    }

    private static readonly Lazy<string[]> BrowserProfileRoots = new(() =>
    {
        static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);
        var local = Folder(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Folder(Environment.SpecialFolder.ApplicationData);

        return new[]
        {
            Path.Combine(local, "Microsoft", "Edge", "User Data"),
            Path.Combine(local, "Google", "Chrome", "User Data"),
            Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"),
            Path.Combine(roaming, "Mozilla", "Firefox", "Profiles")
        }
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    });

    public static bool IsProtectedPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var (roots, windows, caches) = ProtectedRoots.Value;
            foreach (var root in roots)
            {
                if (IsPathWithin(full, root)) return true;
            }
            if (windows.Length > 0 && IsPathWithin(full, windows) && !caches.Any(c => IsPathWithin(full, c))) return true;
            var name = Path.GetFileName(full);
            return ProtectedFileNames.Any(n => name.Equals(n, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("IsProtectedPath check failed for {0}: {1}", path, ex.Message);
            return true;
        }
    }

    private static string GetDownloadsFolder()
    {
        try
        {
            if (SHGetKnownFolderPath(DownloadsKnownFolderId, 0, IntPtr.Zero, out var pointer) == 0)
            {
                try { return Marshal.PtrToStringUni(pointer) ?? string.Empty; }
                finally { CoTaskMemFree(pointer); }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("GetDownloadsFolder failed: {0}", ex.Message);
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([In] Guid rfid, uint dwFlags, IntPtr hToken, [Out] out IntPtr ppszPath);

    [DllImport("ole32.dll", EntryPoint = "CoTaskMemFree")]
    private static extern void CoTaskMemFree(IntPtr pv);

    private static readonly HashSet<string> ExcludedScanDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin",
        "$RECYCLE.BIN",
        "System Volume Information",
        "Recovery",
        "Config.Msi",
        "$WinREAgent",
        "$SysReset",
        "WinSxS"
    };

    public static bool ShouldSkipDirectoryScan(string directoryPath)
    {
        try
        {
            var dirName = Path.GetFileName(directoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(dirName)) return false;
            if (ExcludedScanDirectoryNames.Contains(dirName)) return true;
            if (dirName.StartsWith("$", StringComparison.OrdinalIgnoreCase)) return true;

            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrEmpty(winDir) && IsPathWithin(directoryPath, winDir)) return true;

            return false;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("ShouldSkipDirectoryScan check failed for {0}: {1}", directoryPath, ex.Message);
            return true;
        }
    }

    /// <summary>
    /// Walks a tree, yielding file paths and skipping anything that cannot or should not be traversed.
    /// </summary>
    /// <param name="root">The directory to walk.</param>
    /// <param name="ct">Cancellation, checked per directory and per file.</param>
    /// <param name="skipSystemDirectories">Skips Windows and Program Files subtrees.</param>
    /// <param name="maxEntries">
    /// An upper bound on the number of files yielded, or zero for no bound. A caller that passes a bound must
    /// report that the result is a lower bound — see <see cref="EnumerationLimit"/>. Previews pass a limit
    /// because a cache directory can contain a million files, and a walk with no ceiling can outlast the
    /// interface's patience and produce a total that looks authoritative while being badly incomplete.
    /// </param>
    public static IEnumerable<string> EnumerateFilesSafe(
        string root,
        CancellationToken ct = default,
        bool skipSystemDirectories = false,
        int maxEntries = 0)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) yield break;
        if (maxEntries < 0) throw new ArgumentOutOfRangeException(nameof(maxEntries), "The limit cannot be negative.");
        var yielded = 0;
        var fullRoot = Path.GetFullPath(root);
        var pending = new Stack<string>();
        pending.Push(fullRoot);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = pending.Pop();
            string[] dirs = [];
            try { dirs = Directory.GetDirectories(current); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("EnumerateFilesSafe: skipped unreadable directory {0}: {1}", current, ex.Message);
            }
            foreach (var dir in dirs)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (skipSystemDirectories && ShouldSkipDirectoryScan(dir)) continue;
                    var attrs = File.GetAttributes(dir);
                    if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) continue;
                    pending.Push(dir);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceWarning("EnumerateFilesSafe: skipped directory attributes {0}: {1}", dir, ex.Message);
                }
            }
            var fileList = new List<string>();
            try { fileList.AddRange(Directory.GetFiles(current)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("EnumerateFilesSafe: skipped unreadable files in {0}: {1}", current, ex.Message);
            }
            foreach (var file in fileList)
            {
                ct.ThrowIfCancellationRequested();
                if (maxEntries > 0 && yielded >= maxEntries)
                {
                    NoteLimitReached();
                    yield break;
                }
                bool skip;
                try
                {
                    var attrs = File.GetAttributes(file);
                    skip = (attrs & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceWarning("EnumerateFilesSafe: skipped file attributes {0}: {1}", file, ex.Message);
                    continue;
                }
                if (!skip)
                {
                    yielded++;
                    yield return file;
                }
            }
        }
    }

    /// <summary>
    /// Records that a bounded walk stopped at its ceiling.
    /// </summary>
    /// <remarks>
    /// A count produced by a walk that stopped early is a lower bound, not a total. Presenting it as a total is
    /// the kind of quiet overstatement this product is not allowed to make, so the fact is surfaced and the
    /// caller is expected to put it in front of the user. Held per-thread so two concurrent walks — the
    /// interface previewing while a scheduled run measures — cannot contaminate each other.
    /// </remarks>
    [ThreadStatic]
    private static bool _limitReached;

    internal static void ResetLimit() => _limitReached = false;

    internal static bool LimitReached => _limitReached;

    internal static void NoteLimitReached() => _limitReached = true;

    public static long CalculateSize(string root, CancellationToken ct = default, int? fileLimit = null)
    {
        long total = 0;
        var count = 0;
        foreach (var file in EnumerateFilesSafe(root, ct))
        {
            ct.ThrowIfCancellationRequested();
            try { total = checked(total + new FileInfo(file).Length); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("CalculateSize: skipped inaccessible file {0}: {1}", file, ex.Message);
            }
            if (fileLimit.HasValue && ++count >= fileLimit.Value) break;
        }
        return total;
    }

    public static long DeleteFilesUnder(string root, Func<string, bool>? predicate = null, Action<string>? onDeleted = null, Action<string>? onError = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(root)) return 0;
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("Cleanup root must be absolute.", nameof(root));
        if (!IsApprovedCleanupRoot(root))
            throw new InvalidOperationException($"Refusing to delete files under '{root}': it is not an approved cleanup root. Add it to FileSafety.ApprovedCleanupRoots only after a safety review.");
        predicate ??= static _ => true;
        long deletedBytes = 0;
        // A directory verified earlier in this run is not re-walked for every file in it. The residual race -
        // a same-user process swapping a parent after that verification - is documented in KNOWN_LIMITATIONS.
        var verifiedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in EnumerateFilesSafe(root, ct))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (IsProtectedPath(file) || !predicate(file)) continue;

                // Enumeration skipped reparse points once; this is the second check, immediately before the
                // delete, because a directory can be replaced with a junction between the two. Without it the
                // delete would follow the new link and remove a file outside the approved tree.
                if (IsReparseOrOffline(file) || HasReparseAncestor(root, file, verifiedDirectories))
                {
                    onError?.Invoke($"{file}: skipped because it or a parent directory became a reparse point or offline after enumeration.");
                    continue;
                }

                var info = new FileInfo(file);
                var length = info.Exists ? info.Length : 0;
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
                deletedBytes += length;
                onDeleted?.Invoke(file);
            }
            catch (Exception ex) { onError?.Invoke($"{file}: {ex.Message}"); }
        }
        CleanupEmptyDirectories(root, onError, ct);
        return deletedBytes;
    }

    /// <summary>
    /// True when a path is a reparse point or an offline placeholder, or could not be checked.
    /// </summary>
    /// <remarks>
    /// Used by callers that are about to write somewhere and need the same fail-closed answer deletion gets: a
    /// path that cannot be checked is treated as unsafe rather than assumed safe. An offline file is included
    /// because it can materialise content from elsewhere, and a reparse point because it makes one path mean
    /// another.
    /// </remarks>
    public static bool IsReparseOrOfflineOrUnknown(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return (attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            System.Diagnostics.Trace.TraceWarning("FileSafety: could not read attributes for {0}: {1}", path, ex.Message);
            return true;
        }
    }

    /// <summary>
    /// Re-reads a path's attributes and treats an unreadable path as unsafe.
    /// </summary>
    /// <remarks>
    /// Failing closed matters here: the caller is about to delete the file, and "could not check" must never mean
    /// "probably fine". Offline files are included because they can materialise content from elsewhere.
    /// </remarks>
    private static bool IsReparseOrOffline(string path) => IsReparseOrOfflineOrUnknown(path);

    /// <summary>
    /// Walks the cached parents of a file up to the cleanup root, refusing a reparse point anywhere in the chain.
    /// </summary>
    private static bool HasReparseAncestor(string root, string file, HashSet<string> verifiedDirectories)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var directory = Path.GetDirectoryName(Path.GetFullPath(file));

        while (!string.IsNullOrEmpty(directory))
        {
            if (!verifiedDirectories.Contains(directory))
            {
                if (IsReparseOrOffline(directory)) return true;
                verifiedDirectories.Add(directory);
            }

            var trimmed = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(trimmed, rootFull, StringComparison.OrdinalIgnoreCase)) return false;
            if (!IsPathWithin(directory, root)) return false;

            var parent = Path.GetDirectoryName(directory);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, directory, StringComparison.OrdinalIgnoreCase)) return false;
            directory = parent;
        }

        return false;
    }

    private static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.Length > 3) full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full + (full.Length <= 3 ? string.Empty : Path.DirectorySeparatorChar.ToString());
    }

    public static IEnumerable<string> EnumerateDirectoriesSafe(string root, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) yield break;
        var fullRoot = Path.GetFullPath(root);
        var found = new List<string>();
        var pending = new Stack<string>();
        pending.Push(fullRoot);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = pending.Pop();
            string[] dirs = [];
            try { dirs = Directory.GetDirectories(current); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("EnumerateDirectoriesSafe: skipped unreadable directory {0}: {1}", current, ex.Message);
            }
            foreach (var dir in dirs)
            {
                ct.ThrowIfCancellationRequested();
                bool reparse;
                try { reparse = (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceWarning("EnumerateDirectoriesSafe: skipped directory attributes {0}: {1}", dir, ex.Message);
                    continue;
                }
                if (reparse) continue;
                found.Add(dir);
                pending.Push(dir);
            }
        }
        foreach (var dir in found.OrderByDescending(x => x.Length))
        {
            ct.ThrowIfCancellationRequested();
            yield return dir;
        }
    }

    /// <summary>Removes directories the cleanup has emptied, deepest first.</summary>
    /// <remarks>
    /// The reparse/offline check happens immediately before deletion, not only at enumeration: a directory can
    /// become a reparse point between EnumerateDirectoriesSafe and the delete, and deleting through a reparse
    /// point would remove the target's empty directory instead of a directory under the approved root. The file
    /// path of DeleteFilesUnder re-checks for exactly the same race; the directory path used to skip that check,
    /// which left the stated reparse guarantee enforced only for files. Unreadable attributes are treated as
    /// unsafe and the directory is left alone, like every other fail-closed decision in this class.
    /// </remarks>
    private static void CleanupEmptyDirectories(string root, Action<string>? onError, CancellationToken ct = default)
    {
        try
        {
            foreach (var dir in EnumerateDirectoriesSafe(root, ct))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (IsReparseOrOffline(dir))
                    {
                        onError?.Invoke($"{dir}: skipped because it became a reparse point or offline after enumeration.");
                        continue;
                    }
                    if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
                }
                catch (Exception ex) { onError?.Invoke($"{dir}: {ex.Message}"); }
            }
        }
        catch (Exception ex) { onError?.Invoke($"Directory cleanup: {ex.Message}"); }
    }
}
