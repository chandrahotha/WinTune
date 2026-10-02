using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// Proxy/WinHTTP configuration and battery, sleep and thermal diagnostics.
/// </summary>
/// <remarks>
/// Two themes recur. First, absent is not the same as zero: a timeout of 0 means "never" while a missing
/// setting means "not configured", and a thermal sensor that reports nothing is not a cool processor. Second,
/// disagreement between two configuration sources is itself the finding — a proxy that Internet Options and
/// WinHTTP see differently breaks some applications and not others, which looks like a network fault.
/// </remarks>
public sealed class ConfigurationDiagnosticsTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-config-{Guid.NewGuid():N}");

    // --- Proxy parsing -----------------------------------------------------

    [Theory]
    [InlineData("proxy.corp:8080", "proxy.corp", 8080)]
    [InlineData("proxy.corp", "proxy.corp", null)]
    [InlineData("10.0.0.5:3128", "10.0.0.5", 3128)]
    [InlineData("", null, null)]
    [InlineData(null, null, null)]
    public void AProxyServerValueSplitsIntoHostAndPort(string? server, string? host, int? port)
    {
        NetworkConfigurationService.SplitServer(server, out var actualHost, out var actualPort);

        Assert.Equal(host, actualHost);
        Assert.Equal(port, actualPort);
    }

    [Fact]
    public void APerProtocolProxyTakesTheFirstEntryRatherThanGuessing()
    {
        // "http=a:80;https=b:443" names two different proxies. Reporting one of them as "the proxy" would be a
        // claim about the wrong thing, so the first entry is used and the form is not silently discarded.
        NetworkConfigurationService.SplitServer("http=proxy.corp:8080;https=secure.corp:8443", out var host, out var port);

        Assert.Equal("proxy.corp", host);
        Assert.Equal(8080, port);
    }

    [Fact]
    public void AnOutOfRangePortIsTreatedAsPartOfTheHost()
    {
        NetworkConfigurationService.SplitServer("host:99999", out var host, out var port);

        Assert.Equal("host:99999", host);
        Assert.Null(port);
    }

    [Fact]
    public void ADirectAccessProxyIsNotReportedAsAProxyNamedDirect()
    {
        var state = NetworkConfigurationService.ParseWinHttp("Direct access:  direct");

        Assert.Null(state.Proxy);
        Assert.Equal("direct", state.Access);
    }

    [Fact]
    public void ADirectAccessServerValueIsNotMistakenForAProxy()
    {
        // "Direct access" as the proxy-server value means there is no proxy. Reading it as a host named
        // "Direct access" would report a misconfiguration that does not exist.
        var state = NetworkConfigurationService.ParseWinHttp("Proxy Server: Direct access");

        Assert.Null(state.Proxy);
    }

    [Fact]
    public void WinHttpProxyAndBypassListAreRead()
    {
        var state = NetworkConfigurationService.ParseWinHttp(
            "Default Access Proxy: Per User\n    Proxy Server:  proxy.corp:8080\n    Bypass list:  *.corp;localhost\n    Proxy Overrides:  None\n");

        Assert.Equal("proxy.corp", state.Proxy);
        Assert.Equal("*.corp;localhost", state.BypassList);
    }

    [Fact]
    public void WinHttpOutputWithNoProxyReadsAsDirect()
    {
        var state = NetworkConfigurationService.ParseWinHttp("    Proxy Server:  Direct access\n    Bypass list:  None\n");

        Assert.Null(state.Proxy);
        Assert.Equal("direct", state.Access);
    }

    [Fact]
    public void ADivergenceIsReportedAsSuch()
    {
        var report = new NetworkConfigurationReport(
        [
            new("Internet Options", "proxy.corp", 8080, null, "enabled"),
            new("Environment", null, null, null, "not set"),
            new("win.ini", null, null, null, "not read")
        ], new WinHttpState("other.corp", null, "proxied", false, ""), Divergent: true);

        Assert.True(report.Divergent);
        Assert.Contains("differs", report.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AgreementBetweenSourcesIsNotReportedAsAConflict()
    {
        var report = new NetworkConfigurationReport(
        [
            new("Internet Options", "proxy.corp", 8080, null, "enabled"),
            new("Environment", null, null, null, "not set"),
            new("win.ini", null, null, null, "not read")
        ], new WinHttpState("proxy.corp", null, "proxied", false, ""), Divergent: false);

        Assert.False(report.Divergent);
        Assert.Contains("consistent", report.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoProxyAnywhereIsNotAConflict()
    {
        var report = new NetworkConfigurationReport(
        [
            new("Internet Options", null, null, null, "disabled"),
            new("Environment", null, null, null, "not set"),
            new("win.ini", null, null, null, "not read")
        ], new WinHttpState(null, null, "direct", false, ""), Divergent: false);

        Assert.False(report.Divergent);
        Assert.Equal(0, report.ConfiguredCount);
    }

    // --- Battery -----------------------------------------------------------

    [Fact]
    public void BatteryHistoryDistinguishesChargingFromDischarging()
    {
        var json = """
        [
          {"InstanceName":"BATT0","TimeStamp":133500000000000000,"PowerOnline":1,"ChargingRate":12000,"DischargeRate":0},
          {"InstanceName":"BATT0","TimeStamp":133500060000000000,"PowerOnline":0,"ChargingRate":0,"DischargeRate":8000}
        ]
        """;

        var entries = PowerDiagnosticsService.ParseBatteryHistory(json);

        Assert.Equal(2, entries.Count);
        Assert.Equal("Charging", entries[0].Event);
        Assert.Equal("Discharging", entries[1].Event);
        // The timestamp is a FILETIME. Dividing it by the 100ns unit before converting would place the event
        // in the year 1601; reading it raw as Unix seconds would place it in 1970.
        Assert.True(entries[0].Timestamp.Year > 2000, $"Expected a modern date, got {entries[0].Timestamp:yyyy-MM-dd}.");
    }

    [Fact]
    public void BatteryHistoryWithNoRateStillRecordsThePowerState()
    {
        var json = """[{"InstanceName":"BATT0","TimeStamp":133500000000000000,"PowerOnline":1}]""";

        var entry = PowerDiagnosticsService.ParseBatteryHistory(json).Single();

        Assert.Equal("On AC power", entry.Event);
    }

    [Fact]
    public void BatteryHistoryRowsWithNoTimestampAreSkippedRatherThanInventingOne()
    {
        var json = """[{"InstanceName":"BATT0","PowerOnline":1}]""";

        Assert.Empty(PowerDiagnosticsService.ParseBatteryHistory(json));
    }

    [Fact]
    public void BatteryWearIsComputedFromDesignAndFullChargeCapacity()
    {
        var report = new BatteryHistoryReport([], 5, 5, "50000", "40000", 220, true, "history read");

        // 40000/50000 = 80% of design, so 20% lost.
        Assert.Equal(20.0, report.WearPercent);
    }

    [Fact]
    public void BatteryWearIsUnknownWhenEitherCapacityIsMissing()
    {
        Assert.Null(new BatteryHistoryReport([], 0, 0, null, "40000", 0, true, "read").WearPercent);
        Assert.Null(new BatteryHistoryReport([], 0, 0, "50000", null, 0, true, "read").WearPercent);
        Assert.Null(new BatteryHistoryReport([], 0, 0, null, null, 0, true, "read").WearPercent);
    }

    [Fact]
    public void AnAbsentBatteryHistoryIsReportedAsUnavailableNotAsZeroWear()
    {
        // A desktop has no battery. "0% wear" would be a claim about a battery that does not exist.
        var report = new BatteryHistoryReport([], 0, 0, null, null, 0, false, "no battery reported history");

        Assert.False(report.Available);
        Assert.Null(report.WearPercent);
        Assert.Contains("not available", report.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BatteryWearIsNotDescribedAsAPredictionOfFailure()
    {
        var report = new BatteryHistoryReport([], 0, 0, "50000", "20000", 900, true, "read");

        // 60% wear is normal wear, not a statement about when the battery will die.
        Assert.Equal(60.0, report.WearPercent);
        Assert.DoesNotContain("fail", report.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("replace", report.Summary, StringComparison.OrdinalIgnoreCase);
    }

    // --- Sleep -------------------------------------------------------------

    [Fact]
    public void ATimeoutOfZeroMeansNeverRatherThanUnconfigured()
    {
        var parsed = PowerDiagnosticsService.ParseAcDc(
            "  Current AC Power Setting Index: 0x000002ee\n  Current DC Power Setting Index: 0x00000000\n");

        Assert.NotNull(parsed);
        Assert.Equal(750, parsed!.Value.Ac);
        // This is the whole point: 0x0 is "never", not "no value".
        Assert.Equal(0, parsed.Value.Dc);
    }

    [Fact]
    public void PowercfgOutputWithNoRecognisedIndicesIsNotGivenAFabricatedZero()
    {
        Assert.Null(PowerDiagnosticsService.ParseAcDc("no settings here"));
    }

    [Fact]
    public void ASleepConfigurationOfNeverOnBatteryIsRecognised()
    {
        var configuration = new SleepConfiguration("guid", 10, 0, null, null, 1, "Standby (S3)");

        Assert.True(configuration.NeverSleepsOnBattery);
        Assert.True(configuration.FastStartupEnabled);
        Assert.Contains("never", configuration.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnUnknownSleepTimeoutIsNotReportedAsNever()
    {
        var configuration = new SleepConfiguration("guid", null, null, null, null, null, null);

        Assert.False(configuration.NeverSleepsOnBattery);
        Assert.Contains("unknown", configuration.Summary, StringComparison.OrdinalIgnoreCase);
    }

    // --- Thermal -----------------------------------------------------------

    [Fact]
    public void ThermalReadingIsConvertedFromDeciKelvinToCelsius()
    {
        // ACPI reports tenths of a degree Kelvin. Forgetting the Kelvin offset puts every reading 273 C high.
        var readings = PowerDiagnosticsService.ParseThermal(
            """[{"InstanceName":"ACPI\\Thermal Zone\\TZ00_0","CurrentTemperature":3231,"LoadPercentage":25}]""");

        var reading = readings.Single();
        Assert.Equal(50, reading.TemperatureCelsius);
        Assert.Equal("25%", reading.Load);
    }

    [Fact]
    public void AnImplausibleTemperatureIsRejectedRatherThanReported()
    {
        // A sensor returning zero tenths of a Kelvin would convert to -273 C.
        var readings = PowerDiagnosticsService.ParseThermal("""[{"InstanceName":"X","CurrentTemperature":0}]""");

        Assert.Empty(readings);
    }

    [Fact]
    public void NoThermalSensorIsUnavailableRatherThanACoolProcessor()
    {
        // Most desktop CPUs expose no sensor at all. Reporting that as a comfortable temperature would be the
        // most misleading thing this diagnostic could do.
        var report = new ThermalReport([], [], false, "no thermal sensor reported a reading");

        Assert.False(report.Available);
        Assert.Empty(report.Readings);
        Assert.Contains("not available", report.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0 sensor", report.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AHotSensorIsRaisedAsAnAdvisoryNotAsAFailurePrediction()
    {
        var report = new ThermalReport([new ThermalReading("CPU", 92, "80%")], [], true, "sensors read");

        Assert.Single(report.Hot);
        Assert.Contains("85 C", report.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void TheAdvisoryTemperatureOnlyFiresAtOrAboveTheThreshold()
    {
        // 85 C is where a finding is raised. It is an advisory level chosen to be worth investigating, not a
        // damage threshold: different processors throttle at different temperatures, and a reading one degree
        // below it must not raise anything.
        Assert.Empty(new ThermalReport([new ThermalReading("CPU", 84, null)], [], true, "read").Hot);
        Assert.Single(new ThermalReport([new ThermalReading("CPU", 85, null)], [], true, "read").Hot);
        Assert.Equal(85, ThermalReport.AdvisoryTemperatureCelsius);
    }

    // --- Catalog -----------------------------------------------------------

    [Theory]
    [InlineData("network-configuration")]
    [InlineData("battery-history")]
    [InlineData("sleep-configuration")]
    [InlineData("thermal")]
    public void TheNewConfigurationDiagnosticsAreReadOnlyAndCommunityTier(string id)
    {
        var root = NewRoot();
        try
        {
            var contract = ServiceContainer.Create(root).Catalog.ContractFor(id);

            Assert.NotNull(contract);
            Assert.Equal(OperationRisk.ReadOnly, contract!.Risk);
            Assert.Equal(ProTier.Community, contract.MinimumTier);
            Assert.False(contract.RequiresElevation);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }
}