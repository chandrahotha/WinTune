using System.Globalization;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>One entry from the battery's own charge/discharge history.</summary>
public sealed record BatteryHistoryEntry(DateTimeOffset Timestamp, string Event, string? Detail);

/// <summary>The battery's recorded charge and discharge history.</summary>
public sealed record BatteryHistoryReport(
    IReadOnlyList<BatteryHistoryEntry> Entries,
    int ChargeEvents,
    int DischargeEvents,
    string? DesignCapacity,
    string? FullChargeCapacity,
    int CycleCount,
    bool Available,
    string Reason)
{
    /// <summary>
    /// Charge lost relative to design capacity, as a percentage, or null when either figure is unavailable.
    /// </summary>
    /// <remarks>
    /// This is wear, not a prediction of failure. A battery at 85% of design capacity is a normal, healthy
    /// battery that has been used. Nothing here estimates remaining life, because the honest answer is that it
    /// depends on temperature, charge habits and the number of high-depth cycles, none of which this measures.
    /// </remarks>
    public double? WearPercent =>
        double.TryParse(DesignCapacity, NumberStyles.Float, CultureInfo.InvariantCulture, out var design) &&
        double.TryParse(FullChargeCapacity, NumberStyles.Float, CultureInfo.InvariantCulture, out var full) &&
        design > 0
            ? Math.Round((1 - (full / design)) * 100, 1)
            : null;

    public string Summary => !Available
        ? $"Battery history is not available: {Reason}"
        : $"{ChargeEvents} charge event(s) and {DischargeEvents} discharge event(s) recorded."
          + (CycleCount > 0 ? $" {CycleCount} full charge cycle(s)." : string.Empty)
          + (WearPercent is { } wear ? $" Wear {wear}% against design capacity." : string.Empty);
}

/// <summary>How Windows is configured to sleep, hibernate and turn off the display.</summary>
public sealed record SleepConfiguration(
    string? ActiveScheme,
    int? StandbyTimeoutAcMinutes,
    int? StandbyTimeoutDcMinutes,
    int? HibernateTimeoutAcMinutes,
    int? HibernateTimeoutDcMinutes,
    int? HiberbootEnabled,
    string? SleepStates)
{
    /// <summary>True when Fast Startup is on, which is what actually creates the hibernation file.</summary>
    public bool FastStartupEnabled => HiberbootEnabled == 1;

    /// <summary>
    /// True when the machine is configured never to sleep on battery.
    /// </summary>
    /// <remarks>
    /// A timeout of 0 means "never". On battery power that is a common setting, and it is also the reason a
    /// laptop is found flat. Reported as a fact about the configuration, not as a fault — many people set it
    /// deliberately.
    /// </remarks>
    public bool NeverSleepsOnBattery => StandbyTimeoutDcMinutes == 0;

    public string Summary =>
        $"AC sleep {(StandbyTimeoutAcMinutes is { } a ? (a == 0 ? "never" : a + " min") : "unknown")}, " +
        $"battery sleep {(StandbyTimeoutDcMinutes is { } d ? (d == 0 ? "never" : d + " min") : "unknown")}" +
        (FastStartupEnabled ? ", Fast Startup on" : ", Fast Startup off");
}

/// <summary>A CPU or GPU thermal reading.</summary>
public sealed record ThermalReading(string Component, int TemperatureCelsius, string? Load)
{
    public string Summary => $"{Component}: {TemperatureCelsius} C{(Load is null ? "" : $" ({Load} load)")}";
}

/// <summary>Thermal readings and the power-related warnings they justify.</summary>
public sealed record ThermalReport(
    IReadOnlyList<ThermalReading> Readings,
    IReadOnlyList<string> Warnings,
    bool Available,
    string Reason)
{
    /// <summary>
    /// The temperature at which a finding is raised, not a failure threshold.
    /// </summary>
    /// <remarks>
    /// Sustained above this, a cooling problem is worth looking at. This is deliberately not described as a
    /// damage threshold: different CPUs throttle at different temperatures, and the safe limit depends on the
    /// specific part. A single reading is also not a trend.
    /// </remarks>
    public const int AdvisoryTemperatureCelsius = 85;

    public IReadOnlyList<ThermalReading> Hot => Readings
        .Where(r => r.TemperatureCelsius >= AdvisoryTemperatureCelsius)
        .ToList();

    public string Summary => !Available
        ? $"Thermal information is not available: {Reason}"
        : Readings.Count == 0
            ? "No thermal sensors reported a reading."
            : $"{Readings.Count} thermal sensor(s) reported, {Hot.Count} at or above {AdvisoryTemperatureCelsius} C.";
}

/// <summary>
/// Battery history, sleep configuration, power report and thermal readings.
/// </summary>
/// <remarks>
/// Read-only. Four plan items that share one subject and one set of queries.
/// <para>
/// Thermal data is the honest weak point. Desktop CPUs frequently expose no temperature sensor at all through
/// Windows, and when none is available that is reported as unavailable rather than as a comfortable
/// temperature. A missing sensor and a cool CPU are different facts and the report keeps them apart.
/// </para>
/// </remarks>
public sealed class PowerDiagnosticsService
{
    private readonly PowerShellRunner _ps;
    private readonly JsonlLogger _logger;

    public PowerDiagnosticsService(PowerShellRunner ps, JsonlLogger logger)
    {
        _ps = ps;
        _logger = logger;
    }

    /// <summary>Reports battery charge/discharge history.</summary>
    public async Task<OperationResult> DiagnoseBatteryHistoryAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadBatteryHistoryAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        if (!report.Available)
        {
            ctx.Log(DiagnosticSeverity.Info, "This usually means the machine has no battery, or the driver does not expose one.");
            return ctx.Complete(OperationResultKind.Information, report.Summary);
        }

        foreach (var entry in report.Entries.Take(10))
            ctx.Log(DiagnosticSeverity.Info, $"{entry.Timestamp:yyyy-MM-dd HH:mm} — {entry.Event}{(entry.Detail is null ? "" : $": {entry.Detail}")}");

        if (report.WearPercent is { } wear && wear >= 20)
        {
            ctx.Find(DiagnosticSeverity.Info, $"Battery has lost {wear}% of its design capacity",
                $"The battery reports {report.FullChargeCapacity} mWh against a design capacity of {report.DesignCapacity} mWh, over {report.CycleCount} full cycles.",
                "This is wear, which is normal and expected over a battery's life. It is not a prediction of failure. A battery below roughly 40% of design capacity is usually the point at which replacement is worth considering.");
        }

        return ctx.Complete(OperationResultKind.Information, report.Summary);
    }

    /// <summary>Reads the battery's charge/discharge history.</summary>
    public async Task<BatteryHistoryReport> ReadBatteryHistoryAsync(CancellationToken ct = default)
    {
        // WMI exposes the history on Win32_Battery, older machines only. Absence is normal and is reported as
        // such rather than as an empty history that looks healthy.
        const string script = """
            Get-CimInstance -Namespace root\wmi -ClassName BatteryHistory -ErrorAction SilentlyContinue |
              Select-Object -First LIMIT InstanceName,TimeStamp,PowerOnline,DischargeRate,ChargingRate |
              ConvertTo-Json -Compress
            """;
        var result = await _ps.RunAsync(script.Replace("LIMIT", "500", StringComparison.Ordinal), false, ct, TimeSpan.FromSeconds(45));

        var design = await ReadBatteryPropertyAsync("DesignCapacity", ct);
        var full = await ReadBatteryPropertyAsync("FullChargedCapacity", ct);
        var cycles = await ReadBatteryPropertyAsync("CycleCount", ct);

        var cycleCount = ReadBatteryPropertyCycles(cycles);

        if (!result.Success)
        {
            _logger.Warn("Battery history query failed", new { error = result.StandardError });
            return new([], 0, 0, design, full, cycleCount, false, "the battery history class was not available");
        }
        if (string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            return new([], 0, 0, design, full, cycleCount, false,
                "no battery reported history, which is normal on a desktop or a laptop whose driver does not expose it");
        }

        var entries = ParseBatteryHistory(result.StandardOutput);
        return new(entries,
            entries.Count(e => e.Event.StartsWith("Charge", StringComparison.OrdinalIgnoreCase)),
            entries.Count(e => e.Event.StartsWith("Discharge", StringComparison.OrdinalIgnoreCase)),
            design, full, cycleCount, true, "history read");
    }

    internal static int ReadBatteryPropertyCycles(string? text) =>
        int.TryParse(text, out var value) ? value : 0;

    /// <summary>Reads a numeric battery property, tolerating a class that does not exist.</summary>
    private async Task<string?> ReadBatteryPropertyAsync(string property, CancellationToken ct)
    {
        var script = "(Get-CimInstance -Namespace root\\wmi -ClassName BatteryStaticData -ErrorAction SilentlyContinue)." + property;
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(30));
        if (!result.Success) return null;
        var text = result.StandardOutput.Trim();
        return text.Length == 0 || text.Equals("null", StringComparison.OrdinalIgnoreCase) ? null : text;
    }

    /// <summary>
    /// Parses battery history rows.
    /// </summary>
    /// <remarks>
    /// The WMI timestamp is in the local time zone and expressed in the odd 100-nanosecond units the class
    /// returns, so it is converted explicitly. Reading the raw figure as a Unix timestamp would place every
    /// event in 1970.
    /// </remarks>
    internal static IReadOnlyList<BatteryHistoryEntry> ParseBatteryHistory(string json)
    {
        var entries = new List<BatteryHistoryEntry>();
        JsonRows.ForEachRow(json, element =>
        {
            var timestamp = ReadDate(element, "TimeStamp");
            if (timestamp is null) return;

            var (label, detail) = Describe(
                JsonRows.Flag(element, "PowerOnline"),
                JsonRows.Number(element, "ChargingRate"),
                JsonRows.Number(element, "DischargeRate"));
            entries.Add(new BatteryHistoryEntry(timestamp.Value, label, detail));
        });
        return entries.OrderBy(e => e.Timestamp).ToList();
    }

    private static (string Label, string? Detail) Describe(bool? online, double? charge, double? discharge)
    {
        if (online == true && charge is > 0) return ("Charging", $"{charge:0} mW");
        if (online == false && discharge is > 0) return ("Discharging", $"{discharge:0} mW");
        if (online == true) return ("On AC power", null);
        if (online == false) return ("On battery", null);
        return ("State change", null);
    }

    /// <summary>Reports sleep, hibernate and Fast Startup configuration.</summary>
    public async Task<OperationResult> DiagnoseSleepConfigurationAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadSleepConfigurationAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        if (report.NeverSleepsOnBattery)
        {
            ctx.Find(DiagnosticSeverity.Info, "This machine is configured never to sleep on battery power",
                "The standby timeout on DC power is 0, which means never. The machine stays awake on battery until it is switched off or flat.",
                "Many people set this deliberately. If the machine is found flat and you did not expect it, this is the setting to look at.");
        }

        return ctx.Complete(OperationResultKind.Information, report.Summary);
    }

    /// <summary>Reads the sleep configuration from the active power scheme.</summary>
    public async Task<SleepConfiguration> ReadSleepConfigurationAsync(CancellationToken ct = default)
    {
        const string script = "powercfg /getactivescheme";
        var active = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(20));
        var scheme = active.Success
            ? System.Text.RegularExpressions.Regex.Match(active.StandardOutput, @"([0-9a-fA-F-]{36})").Value is { Length: > 0 } guid
                ? guid
                : null
            : null;

        var standby = await ReadPowercfgValueAsync(scheme, "SUB_SLEEP", "STANDBYIDLE", ct);
        var hibernate = await ReadPowercfgValueAsync(scheme, "SUB_SLEEP", "HibernateIdle", ct);
        var hiberboot = await ReadPowercfgValueAsync(scheme, "SUB_SLEEP", "HiberbootEnabled", ct);

        return new SleepConfiguration(
            scheme,
            standby?.Ac, standby?.Dc,
            hibernate?.Ac, hibernate?.Dc,
            hiberboot?.Ac is { } hb ? hb : null,
            await ReadSleepStatesAsync(ct));
    }

    /// <summary>The AC and DC halves of a <c>powercfg</c> setting.</summary>
    internal readonly record struct AcDc(int? Ac, int? Dc);

    private async Task<AcDc?> ReadPowercfgValueAsync(string? scheme, string subgroup, string setting, CancellationToken ct)
    {
        if (scheme is null) return null;
        var script = $"powercfg /query {scheme} {subgroup} {setting}";
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(20));
        return result.Success ? ParseAcDc(result.StandardOutput) : null;
    }

    /// <summary>
    /// Extracts the AC and DC values from a <c>powercfg /query</c> block.
    /// </summary>
    /// <remarks>
    /// The output lists "Current AC Power Setting Index" and "Current DC Power Setting Index" with a hex value.
    /// 0x0 means never, so it is returned as 0 rather than treated as "no value" — the difference between
    /// "never sleeps" and "not configured" is the whole point of this reading.
    /// </remarks>
    internal static AcDc? ParseAcDc(string output)
    {
        int? ac = null;
        int? dc = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            var hex = System.Text.RegularExpressions.Regex.Match(line, @"0x[0-9a-fA-F]+").Value;
            if (hex.Length == 0 || !int.TryParse(hex[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) continue;
            if (line.Contains("AC Power", StringComparison.OrdinalIgnoreCase)) ac = value;
            else if (line.Contains("DC Power", StringComparison.OrdinalIgnoreCase)) dc = value;
        }
        return ac is null && dc is null ? null : new AcDc(ac, dc);
    }

    private async Task<string?> ReadSleepStatesAsync(CancellationToken ct)
    {
        var result = await _ps.RunAsync("powercfg /a", false, ct, TimeSpan.FromSeconds(20));
        return result.Success ? result.StandardOutput.Trim() : null;
    }

    /// <summary>Reports thermal readings and power-related warnings.</summary>
    public async Task<OperationResult> DiagnoseThermalAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadThermalAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        if (!report.Available)
        {
            ctx.Log(DiagnosticSeverity.Info, "Most desktop processors expose no temperature sensor through Windows. This is a hardware limitation, not a fault.");
            return ctx.Complete(OperationResultKind.Information, report.Summary);
        }

        foreach (var reading in report.Readings)
            ctx.Log(DiagnosticSeverity.Info, reading.Summary);

        foreach (var hot in report.Hot)
        {
            ctx.Find(DiagnosticSeverity.Warning, $"Sustained high temperature: {hot.Component}",
                $"{hot.Component} is reporting {hot.TemperatureCelsius} C, at or above the {ThermalReport.AdvisoryTemperatureCelsius} C advisory level.",
                "Check airflow, dust in the heatsink and fan operation. Throttling and unexpected shutdowns both follow sustained heat. The safe limit depends on the specific processor, so compare against the manufacturer's figure.");
        }

        return ctx.Complete(report.Hot.Count == 0 ? OperationResultKind.Information : OperationResultKind.UserActionRequired, report.Summary);
    }

    /// <summary>
    /// Reads CPU temperature from the hardware WMI namespace.
    /// </summary>
    /// <remarks>
    /// Only a handful of desktop CPUs publish a temperature through this interface; most return nothing at all.
    /// An empty result is reported as unavailable, and never as a reading of zero or as a cool machine.
    /// </remarks>
    public async Task<ThermalReport> ReadThermalAsync(CancellationToken ct = default)
    {
        const string script = """
            Get-CimInstance -Namespace root\wmi -ClassName MSAcpi_ThermalZoneTemperature -ErrorAction SilentlyContinue |
              Select-Object -First 20 InstanceName,CurrentTemperature,LoadPercentage |
              ConvertTo-Json -Compress
            """;
        var result = await _ps.RunAsync(script, false, ct, TimeSpan.FromSeconds(30));
        if (!result.Success)
        {
            _logger.Warn("Thermal query failed", new { error = result.StandardError });
            return new([], [], false, "the thermal class was not available");
        }
        if (string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            return new([], [], false, "no thermal sensor reported a reading; most desktop processors do not expose one");
        }

        var readings = ParseThermal(result.StandardOutput);
        return readings.Count == 0
            ? new([], [], false, "the sensors reported no usable temperature")
            : new(readings, [], true, "sensors read");
    }

    internal static IReadOnlyList<ThermalReading> ParseThermal(string json)
    {
        var readings = new List<ThermalReading>();
        JsonRows.ForEachRow(json, element =>
        {
            // ACPI reports temperature in tenths of a degree Kelvin. Without the Kelvin offset every reading
            // lands 273 degrees high.
            if (JsonRows.Number(element, "CurrentTemperature") is not { } deciKelvin) return;
            var celsius = Math.Round(deciKelvin / 10.0 - 273.15, 1);
            if (celsius < -20 || celsius > 150) return;

            var load = JsonRows.Number(element, "LoadPercentage") is { } pct
                ? pct.ToString("0", CultureInfo.InvariantCulture) + "%"
                : null;
            readings.Add(new ThermalReading(
                JsonRows.Str(element, "InstanceName") is { Length: > 0 } name ? name : "Thermal zone",
                (int)Math.Round(celsius),
                load));
        });
        return readings;
    }

    private static DateTimeOffset? ReadDate(System.Text.Json.JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind != System.Text.Json.JsonValueKind.Number || !value.TryGetInt64(out var raw)) return null;
        // BatteryHistory.TimeStamp is a FILETIME: 100-nanosecond intervals since 1601-01-01. Reading the raw
        // figure as a Unix timestamp would place every event in 1970, and dividing by the 100ns unit before
        // handing it to FromFileTimeUtc would place it in 1601.
        if (raw <= 0) return null;
        try { return new DateTimeOffset(DateTime.FromFileTimeUtc(raw).ToLocalTime()); }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}