using WinTune.Services;

namespace WinTune.Tests;

public sealed class DuplicateFileServiceTests
{
    [Fact]
    public async Task FindAsync_FindsAllDuplicates_InGroupsLargerThanFormerCandidateCap()
    {
        var dir = Path.Combine(Path.GetTempPath(), "WinTune-Dupes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // 15 identical files: the old per-size candidate cap of 12 could hide duplicates 13-15.
            var identical = new string('a', 500);
            for (var i = 0; i < 15; i++)
                File.WriteAllText(Path.Combine(dir, $"same{i}.txt"), identical);
            File.WriteAllText(Path.Combine(dir, "other.txt"), new string('b', 300));

            var results = await new DuplicateFileService().FindAsync(dir, 1, 100);

            Assert.Equal(14, results.Count);
            Assert.All(results, item => Assert.Equal(500, item.SizeBytes));
            Assert.All(results, item => Assert.Equal("Duplicate", item.Category));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
