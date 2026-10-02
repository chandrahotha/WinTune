using WinTune.Infrastructure;
using WinTune.Services;

namespace WinTune.Tests;

public sealed class StorageServiceTests
{
    [Fact]
    public async Task FindLargeFilesAsync_ReturnsTrueTopN_RegardlessOfEnumerationOrder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "WinTune-Storage-" + Guid.NewGuid().ToString("N"));
        var log = Path.Combine(Path.GetTempPath(), "WinTune-Storage-Log-" + Guid.NewGuid().ToString("N") + ".jsonl");
        Directory.CreateDirectory(dir);
        try
        {
            long[] sizes = [150, 400, 250, 900, 300];
            for (var i = 0; i < sizes.Length; i++)
                File.WriteAllBytes(Path.Combine(dir, $"f{i}.bin"), new byte[sizes[i]]);

            var logger = new JsonlLogger(log);
            var storage = new StorageService(new PowerShellRunner(new ProcessRunner(logger)), new DuplicateFileService());

            var top = await storage.FindLargeFilesAsync(dir, 100, 2);

            Assert.Equal(2, top.Count);
            Assert.Equal(900, top[0].SizeBytes);
            Assert.Equal(400, top[1].SizeBytes);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
            try { if (File.Exists(log)) File.Delete(log); } catch { }
        }
    }

    [Fact]
    public void ParseJsonObjects_ParsesSingleObjectArrayAndInvalidInput()
    {
        var single = StorageService.ParseJsonObjects("{\"FriendlyName\":\"Samsung SSD\",\"MediaType\":\"SSD\",\"BusType\":\"NVMe\"}");
        Assert.Single(single);
        Assert.Equal("SSD", single[0]["MediaType"]);
        Assert.Equal("NVMe", single[0]["BusType"]);

        var array = StorageService.ParseJsonObjects("[{\"FriendlyName\":\"Disk 1\",\"HealthStatus\":\"OK\"},{\"FriendlyName\":\"Disk 2\",\"HealthStatus\":\"Warning\"}]");
        Assert.Equal(2, array.Count);
        Assert.Equal("OK", array[0]["HealthStatus"]);
        Assert.Equal("Warning", array[1]["HealthStatus"]);

        Assert.Empty(StorageService.ParseJsonObjects("not json"));
        Assert.Empty(StorageService.ParseJsonObjects(""));
        Assert.Empty(StorageService.ParseJsonObjects(null!));
    }

    [Fact]
    public async Task FindLargeFilesAsync_HonorsCancellation()
    {
        var dir = Path.Combine(Path.GetTempPath(), "WinTune-StorageCancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            for (var i = 0; i < 5; i++)
                File.WriteAllBytes(Path.Combine(dir, $"file{i}.bin"), new byte[200]);

            var logger = new JsonlLogger(Path.Combine(dir, "log.jsonl"));
            var storage = new StorageService(new PowerShellRunner(new ProcessRunner(logger)), new DuplicateFileService());

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await storage.FindLargeFilesAsync(dir, 100, 10, cts.Token));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
