using System.Reflection;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public sealed class HealthServiceTests
{
    [Fact]
    public void TheHealthDiagnosisHoldsNoProcessLaunchDependency()
    {
        // Pinned structurally rather than by timing, because the failure it prevents was a timeout: the pending
        // restart check used to shell out to PowerShell with a 15-second budget, and a cold start on a loaded
        // machine spends all of that before running a command. That made WinTune's most-used diagnosis depend on
        // how fast another process happens to boot (BUG-046). The registry needs no process at all, and this test
        // is what keeps a process-launch dependency from creeping back onto this path.
        Assert.DoesNotContain(typeof(SystemHealthService).GetConstructors()
            .SelectMany(c => c.GetParameters()), p => p.ParameterType == typeof(PowerShellRunner));

        var fieldTypes = typeof(SystemHealthService)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Select(f => f.FieldType.Name)
            .ToList();

        Assert.DoesNotContain(fieldTypes, n => n.Contains("PowerShell", StringComparison.Ordinal));
        Assert.DoesNotContain(fieldTypes, n => n.Contains("Process", StringComparison.Ordinal));
    }

    [Fact]
    public void HealthDropsWhenSystemDriveIsNearlyFull()
    {
        var logger = new JsonlLogger(Path.Combine(Path.GetTempPath(), "wintune-test-health.jsonl"));
        var ps = new PowerShellRunner(new ProcessRunner(logger));
        var service = new SystemHealthService(logger);
        var disk = new DiskSummary("C:", "C:\\", 100, 5, "Fixed", "NTFS");
        var snapshot = new SystemSnapshot("Windows", "1", true, TimeSpan.FromHours(1), new[] { disk }, 16L << 30, 4L << 30, "TEST-PC", "TEST", "x64", "Windows", true);
        Assert.True(service.CalculateHealth(snapshot) < 90);
    }

    [Fact]
    public void GetSnapshot_EnumeratesFixedDrivesWithoutThrowing()
    {
        var logger = new JsonlLogger(Path.Combine(Path.GetTempPath(), "wintune-test-health3.jsonl"));
        var service = new SystemHealthService(logger);

        var snapshot = service.GetSnapshot();

        var expected = DriveInfo.GetDrives().Count(d => d.DriveType == DriveType.Fixed && d.IsReady);
        Assert.Equal(expected, snapshot.Disks.Count);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.Build));
    }

    [Fact]
    public void AdminChecker_DoesNotThrow()
    {
        var _ = AdminChecker.IsAdministrator();
    }

    [Fact]
    public void HealthIsNeverBelowZero()
    {
        var logger = new JsonlLogger(Path.Combine(Path.GetTempPath(), "wintune-test-health2.jsonl"));
        var ps = new PowerShellRunner(new ProcessRunner(logger));
        var service = new SystemHealthService(logger);
        var disk = new DiskSummary("C:", "C:\\", 100, 0, "Fixed", "NTFS");
        var snapshot = new SystemSnapshot("Windows", "1", false, TimeSpan.FromDays(100), new[] { disk }, 16L << 30, 0, "TEST-PC", "TEST", "x64", "Windows", true);
        Assert.InRange(service.CalculateHealth(snapshot), 0, 100);
    }

    [Theory]
    [InlineData("Windows 10 Pro", "26200", "Windows 11 Pro")]
    [InlineData("Windows 10 Home", "22631", "Windows 11 Home")]
    [InlineData("Windows 10 Pro", "19045", "Windows 10 Pro")]
    [InlineData("Windows 11 Pro", "26200", "Windows 11 Pro")]
    [InlineData("Windows Server 2025 Standard", "26100", "Windows Server 2025 Standard")]
    [InlineData("Windows 10 Pro", "not-a-number", "Windows 10 Pro")]
    [InlineData("", "26200", "Windows")]
    [InlineData(null, "19045", "Windows")]
    public void EditionReflectsWindows11Builds(string? productName, string build, string expected)
    {
        Assert.Equal(expected, SystemHealthService.DescribeEdition(productName, build));
    }
}
