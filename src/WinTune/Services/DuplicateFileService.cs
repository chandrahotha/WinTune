using System.Security.Cryptography;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

public sealed class DuplicateFileService
{
    public async Task<IReadOnlyList<StorageItem>> FindAsync(string root, long minimumBytes, int maxResults, CancellationToken ct = default, Action<int>? onProgress = null)
    {
        return await Task.Run(() =>
        {
            var candidates = new Dictionary<long, List<string>>();
            var scanned = 0;
            foreach (var file in FileSafety.EnumerateFilesSafe(root, ct, skipSystemDirectories: true))
            {
                ct.ThrowIfCancellationRequested();
                scanned++;
                if ((scanned % 1000) == 0) onProgress?.Invoke(scanned);
                try
                {
                    var info = new FileInfo(file);
                    if (info.Length < minimumBytes) continue;
                    if (!candidates.TryGetValue(info.Length, out var list)) candidates[info.Length] = list = [];
                    list.Add(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceWarning("Duplicate scan skipped candidate {0}: {1}", file, ex.Message);
                }
            }

            var results = new List<StorageItem>();
            foreach (var group in candidates.Values.Where(g => g.Count > 1))
            {
                ct.ThrowIfCancellationRequested();
                // Fast path: quick header check to discard distinct files before computing full SHA256
                var subGroups = PartitionByQuickHeader(group, ct);
                foreach (var subGroup in subGroups.Where(sg => sg.Count > 1))
                {
                    ct.ThrowIfCancellationRequested();
                    var hashes = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var file in subGroup)
                    {
                        ct.ThrowIfCancellationRequested();
                        string hash;
                        try
                        {
                            var lengthBeforeHash = new FileInfo(file).Length;
                            hash = Hash(file, ct);
                            if (new FileInfo(file).Length != lengthBeforeHash) continue;
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            System.Diagnostics.Trace.TraceWarning("Duplicate hash failed for {0}: {1}", file, ex.Message);
                            continue;
                        }
                        if (!hashes.TryGetValue(hash, out var same)) hashes[hash] = same = [];
                        same.Add(file);
                    }
                    foreach (var same in hashes.Values.Where(x => x.Count > 1))
                    {
                        foreach (var file in same.Skip(1))
                        {
                            long length;
                            try { length = new FileInfo(file).Length; }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                System.Diagnostics.Trace.TraceWarning("Duplicate length query failed for {0}: {1}", file, ex.Message);
                                continue;
                            }
                            results.Add(new StorageItem("Duplicate", file, length, "Review", "Open containing folder", $"Duplicate group with {same.Count} identical files. WinTune never auto-deletes duplicates."));
                            if (results.Count >= maxResults) return (IReadOnlyList<StorageItem>)results;
                        }
                    }
                }
            }
            return (IReadOnlyList<StorageItem>)results.OrderByDescending(x => x.SizeBytes).ToArray();
        }, ct);
    }

    private static List<List<string>> PartitionByQuickHeader(List<string> files, CancellationToken ct)
    {
        var groups = new List<List<string>>();
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var matched = false;
            foreach (var g in groups)
            {
                if (QuickHeaderEqual(g[0], file))
                {
                    g.Add(file);
                    matched = true;
                    break;
                }
            }
            if (!matched) groups.Add([file]);
        }
        return groups;
    }

    private static bool QuickHeaderEqual(string file1, string file2)
    {
        try
        {
            var b1 = new byte[4096];
            var b2 = new byte[4096];
            using var s1 = new FileStream(file1, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var s2 = new FileStream(file2, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var r1 = s1.Read(b1, 0, b1.Length);
            var r2 = s2.Read(b2, 0, b2.Length);
            if (r1 != r2) return false;
            return b1.AsSpan(0, r1).SequenceEqual(b2.AsSpan(0, r2));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("QuickHeaderEqual check failed: {0}", ex.Message);
            return false;
        }
    }

    private static string Hash(string file, CancellationToken ct)
    {
        using var sha = SHA256.Create();
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 128 * 1024, FileOptions.SequentialScan);
        var buffer = new byte[128 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            sha.TransformBlock(buffer, 0, read, null, 0);
        }
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexString(sha.Hash ?? Array.Empty<byte>());
    }
}
