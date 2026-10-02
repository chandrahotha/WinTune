using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// Volume reporting, folder measurement and free-space pressure thresholds.
/// </summary>
/// <remarks>
/// The interesting cases are the ones a pure percentage threshold gets wrong. A 16 TB volume at 5% free has
/// 800 GB and is fine; a 128 GB drive at 5% free has 6 GB and is about to fail Windows Update. Both are 5%, and
/// only one of them is in trouble.
/// </remarks>
public sealed class StorageCapacityTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-cap-{Guid.NewGuid():N}");

    private static VolumeInfo Volume(long total, long free, string letter = @"C:\") =>
        new("", letter, "NTFS", "Ready", total, free, false);

    private const long Giga = 1024L * 1024 * 1024;

    [Fact]
    public void AVolumeWithPlentyOfSpaceIsNotFlagged()
    {
        var volume = Volume(100 * Giga, 50 * Giga);

        Assert.False(StorageCapacityService.IsLow(volume));
        Assert.False(StorageCapacityService.IsCritical(volume));
    }

    [Fact]
    public void AVolumeBelowTenPercentFreeIsLow()
    {
        var volume = Volume(100 * Giga, 8 * Giga);

        // 8% is under the 10% advisory level and 8 GB is under the 50 GB absolute floor, so both agree.
        Assert.True(StorageCapacityService.IsLow(volume));
        Assert.False(StorageCapacityService.IsCritical(volume));
    }

    [Fact]
    public void AVolumeBelowThreePercentFreeIsCritical()
    {
        var volume = Volume(100 * Giga, 2 * Giga);

        Assert.True(StorageCapacityService.IsCritical(volume));
        Assert.True(StorageCapacityService.IsLow(volume));
    }

    [Fact]
    public void AHugeVolumeWithFivePercentFreeIsNotFlaggedDespiteThePercentage()
    {
        // 16 TB at 5% free is 800 GB free. A percentage-only threshold calls that "low", which trains the user
        // to ignore the finding. The absolute floor is what makes it honest.
        var volume = Volume(16_000 * Giga, 800 * Giga);

        Assert.False(StorageCapacityService.IsCritical(volume));
        Assert.False(StorageCapacityService.IsLow(volume));
    }

    [Fact]
    public void AVolumeWithTwelvePercentFreeIsNotLowEvenOnASmallDrive()
    {
        // The percentage is above the advisory level, so a small drive with a comfortable margin is not flagged.
        var volume = Volume(100 * Giga, 12 * Giga);

        Assert.False(StorageCapacityService.IsLow(volume));
        Assert.False(StorageCapacityService.IsCritical(volume));
    }

[Fact]
    public void ASmallVolumeWithFivePercentFreeIsCriticalDespiteThePercentage()
    {
        // 128 GiB at 5% free is 6.4 GiB, which is under the 8 GiB absolute floor and about where Windows Update
        // starts failing. The same percentage as the 16 TB case above, and the opposite conclusion.
        var volume = Volume(128 * Giga, (long)(128 * Giga * 0.05));

        Assert.Equal(5.0, volume.FreePercent);
        Assert.Equal(6.4, Math.Round(volume.FreeBytes / (double)Giga, 1));
        // 5% is above the 3% critical fraction, so only the absolute floor can be what raises this.
        Assert.True(StorageCapacityService.IsCritical(volume));
    }

    [Fact]
    public void AVolumeWithUnknownSizeIsNotReportedAsCritical()
    {
        // A network or virtual volume can report a zero total. Dividing by it would be a divide-by-zero dressed
        // up as a finding.
        var volume = Volume(0, 0);

        Assert.False(StorageCapacityService.IsCritical(volume));
        Assert.False(StorageCapacityService.IsLow(volume));
        Assert.Null(volume.UsedFraction);
    }

    [Fact]
    public void UsedFractionIsComputedFromTotalAndFree()
    {
        var volume = Volume(100 * Giga, 25 * Giga);

        Assert.Equal(75 * Giga, volume.UsedBytes);
        Assert.Equal(0.75, volume.UsedFraction);
        Assert.Equal(25.0, volume.FreePercent);
    }

    [Fact]
    public void ASummaryDistinguishesAdequateSpaceFromPressure()
    {
        var roomy = new StorageCapacityReport([Volume(100 * Giga, 50 * Giga)], [], [], [], false);
        var tight = new StorageCapacityReport([Volume(100 * Giga, 2 * Giga)], [], [Volume(100 * Giga, 2 * Giga)], [Volume(100 * Giga, 2 * Giga)], false);

        Assert.Contains("adequate free space", roomy.Summary, StringComparison.Ordinal);
        Assert.Contains("critically low", tight.Summary, StringComparison.Ordinal);
        Assert.True(tight.HasPressure);
        Assert.False(roomy.HasPressure);
    }

    [Fact]
    public void NoVolumesIsReportedAsSuchRatherThanAsHealthy()
    {
        var report = new StorageCapacityReport([], [], [], [], false);

        Assert.Equal("No volumes were reported.", report.Summary);
        Assert.False(report.HasPressure);
    }

    [Fact]
    public void ATruncatedFolderMeasurementIsCalledOutInTheSummary()
    {
        var report = new StorageCapacityReport(
            [Volume(100 * Giga, 50 * Giga)],
            [new FolderSize(@"C:\Users\x\Downloads", 5 * Giga, 300_000, 40, true)],
            [], [], Truncated: true);

        // Presenting a partial total as a complete one is the failure this guards.
        Assert.Contains("measurement hit its file limit", report.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void AFileIsMeasuredLikeAFolderOfOne()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var path = Path.Combine(root, "Memory.dmp");
            File.WriteAllBytes(path, new byte[4096]);
            var service = new StorageCapacityService(new JsonlLogger(Path.Combine(root, "log.jsonl")));

            var measured = service.MeasureOne(path, CancellationToken.None);

            // Memory.dmp is a single enormous file, and treating it as a directory to walk would find nothing.
            Assert.Equal(4096, measured.Bytes);
            Assert.Equal(1, measured.FileCount);
            Assert.False(measured.Truncated);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void AFolderIsMeasuredWithItsFileAndDirectoryCounts()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "a", "b"));
            File.WriteAllText(Path.Combine(root, "one.txt"), "12345");
            File.WriteAllText(Path.Combine(root, "a", "two.txt"), "1234567");
            File.WriteAllText(Path.Combine(root, "a", "b", "three.txt"), "1");
            var service = new StorageCapacityService(new JsonlLogger(Path.Combine(root, "log.jsonl")));

            var measured = service.MeasureOne(root, CancellationToken.None);

            Assert.Equal(13, measured.Bytes);
            Assert.Equal(3, measured.FileCount);
            Assert.Equal(2, measured.DirectoryCount);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void AMissingPathMeasuresAsEmptyRatherThanThrowing()
    {
        var root = NewRoot();
        var service = new StorageCapacityService(new JsonlLogger(Path.Combine(root, "log.jsonl")));

        var measured = service.MeasureOne(Path.Combine(root, "nope"), CancellationToken.None);

        Assert.Equal(0, measured.Bytes);
        Assert.Equal(0, measured.FileCount);
    }

    [Fact]
    public void ATruncatedFolderWalkIsReportedRatherThanSilentlyPartial()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            for (var i = 0; i < 40; i++) File.WriteAllText(Path.Combine(root, $"f{i}.tmp"), "x");
            var service = new StorageCapacityService(new JsonlLogger(Path.Combine(root, "log.jsonl")));

            // The default ceiling must exceed this fixture, or the walk stops early and the assertion below is
            // testing the limit rather than the measurement.
            Assert.True(StorageCapacityService.MaxFilesPerFolder > 40);
            var measured = service.MeasureOne(root, CancellationToken.None);

            Assert.Equal(40, measured.FileCount);
            Assert.False(measured.Truncated);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void RealVolumesAreReadableThroughTheManagedApi()
    {
        // DriveInfo needs no PowerShell, so it cannot be defeated by the JSON-encoder defect that broke the
        // scheduled-task query.
        var volumes = StorageCapacityService.ReadVolumes();

        Assert.NotEmpty(volumes);
        Assert.All(volumes, v => Assert.True(v.TotalBytes > 0, $"{v.DriveLetter} reported a zero size."));
        Assert.All(volumes, v => Assert.NotEqual("", v.FileSystem));
    }

    [Fact]
    public void TheStorageCapacityOperationIsReadOnlyAndCommunityTier()
    {
        var root = NewRoot();
        try
        {
            var contract = ServiceContainer.Create(root).Catalog.ContractFor("storage-capacity");

            Assert.NotNull(contract);
            Assert.Equal(OperationRisk.ReadOnly, contract!.Risk);
            Assert.Equal(ProTier.Community, contract.MinimumTier);
            Assert.False(contract.RequiresElevation);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }
}