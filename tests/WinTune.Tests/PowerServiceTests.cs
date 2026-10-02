using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public sealed class PowerServiceTests
{
    [Fact]
    public void ParseBattery_ParsesChargingBattery()
    {
        var battery = PowerService.ParseBattery("{\"BatteryStatus\":6,\"EstimatedChargeRemaining\":55,\"Name\":\"DELL XPS\"}");

        Assert.NotNull(battery);
        Assert.True(battery!.IsPresent);
        Assert.True(battery.IsCharging);
        Assert.Equal(55, battery.Percent);
        Assert.Equal("Charging", battery.Status);
    }

    [Fact]
    public void ParseBattery_ParsesArrayWithFullyChargedCode()
    {
        var battery = PowerService.ParseBattery("[{\"BatteryStatus\":3,\"EstimatedChargeRemaining\":100}]");

        Assert.NotNull(battery);
        Assert.False(battery!.IsCharging);
        Assert.Equal(100, battery.Percent);
        Assert.Equal("Fully charged", battery.Status);
    }

    [Fact]
    public void ParseBattery_NullEmptyOrInvalidInput_ReturnsNull()
    {
        Assert.Null(PowerService.ParseBattery(null!));
        Assert.Null(PowerService.ParseBattery(""));
        Assert.Null(PowerService.ParseBattery("null"));
        Assert.Null(PowerService.ParseBattery("not json"));
    }

    [Fact]
    public void BatteryReportPath_WritesToWinTuneReportsFolderNotUserDocuments()
    {
        var path = PowerService.BatteryReportPath(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var directory = Path.GetDirectoryName(path);

        Assert.Equal("WinTune-Battery-20260102-030405.html", Path.GetFileName(path));
        Assert.Equal(AppDataPaths.Resolve().ReportsDirectory, directory);
        Assert.NotEqual(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), directory);
    }
}
