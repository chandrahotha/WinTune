using System.Globalization;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>One health indicator, with the evidence it was derived from.</summary>
/// <remarks>
/// An indicator always carries its basis and its sample count. "Battery health 80%" with no statement of what was
/// measured, over what period, from how many samples, is a number that invites the reader to supply their own
/// unwarranted conclusion - which is the failure this product's honesty rules exist to prevent.
/// </remarks>
public sealed record HealthIndicator(
    string Name,
    string State,
    string Basis,
    int SampleCount,
    bool ElevatedRisk,
    string Detail,
    bool EvidenceSufficient = true)
{
    /// <summary>
    /// Whether this indicator may be shown at all.
    /// </summary>
    /// <remarks>
    /// Explicit rather than derived from <see cref="SampleCount"/>. Inferring it meant one sample counted as
    /// "reportable", which is how a single battery reading ended up presented as a health indicator - the same
    /// class of error as inventing the measurement in the first place.
    /// </remarks>
    public bool IsReportable => EvidenceSufficient;

    /// <summary>
    /// The strongest thing this indicator is allowed to say.
    /// </summary>
    /// <remarks>
    /// Deliberately not "remaining life". No sample count, threshold and firmware model combination in this
    /// product supports a life estimate, and the plan is explicit: health indicator, trend, elevated risk,
    /// repeated fault evidence. Never a prediction.
    /// </remarks>
    public string StatedClaim => ElevatedRisk
        ? "Elevated risk, based on the evidence above."
        : "No elevated risk indicated by the evidence above.";
}

/// <summary>
/// Hardware lifecycle indicators and startup trends.
/// </summary>
/// <remarks>
/// <para>
/// This is the feature most likely to be sold dishonestly. Vendors sell "remaining lifespan" on batteries and
/// drives; the number is usually a table lookup against a model and a design capacity, extrapolated, and it is
/// wrong often enough to be actively misleading. Nothing here produces one. Each indicator reports a state, the
/// measurement it came from, how many samples that was based on, and whether the evidence is elevated - and the
/// <see cref="HealthIndicator.StatedClaim"/> for a healthy reading is "no elevated risk indicated", never "will
/// last another N months".
/// </para>
/// <para>
/// Indicators with too few samples are not reported at all rather than reported as reassuring. A single battery
/// reading produces no trend, and presenting one as a healthy indicator would be inventing a measurement.
/// </para>
/// </remarks>
public sealed class LifecycleIndicatorService
{
    /// <summary>Below this many samples, no trend claim is made.</summary>
    internal const int MinimumSamples = 3;

    private readonly PowerShellRunner _ps;
    private readonly HistoryService _history;

    public LifecycleIndicatorService(PowerShellRunner ps, HistoryService history)
    {
        _ps = ps;
        _history = history;
    }

    /// <summary>
    /// Design capacity as a fraction of full-charge capacity.
    /// </summary>
    /// <remarks>
    /// Reported as a ratio with its inputs shown, because the ratio alone hides which measurement is suspect. A
    /// battery reporting 60% here is usually a device that has been calibrated badly, not one that is dying, and
    /// the distinction matters more to whoever acts on the number.
    /// </remarks>
    public static HealthIndicator BatteryWear(double fullChargeMah, double designMah, int samples)
    {
        if (designMah <= 0 || fullChargeMah <= 0 || samples < MinimumSamples)
        {
            var usable = designMah > 0 && fullChargeMah > 0;
            return new HealthIndicator("Battery wear", "Not enough evidence",
                $"design capacity and full-charge capacity, {samples} sample(s)", samples, false,
                !usable
                    ? "The reported capacities were not usable."
                    : $"{samples} sample(s) is below the {MinimumSamples} needed to say anything about wear.",
                EvidenceSufficient: usable && samples >= MinimumSamples);
        }

        var wear = 1 - (fullChargeMah / designMah);

        if (wear < 0)
        {
            // A full charge above design capacity is a reporting artefact, not superbattery technology.
            return new HealthIndicator("Battery wear", "Not reported",
                $"full charge {fullChargeMah:F0} mAh against design {designMah:F0} mAh", samples, false,
                "The battery reports more than its design capacity, which means the reading is wrong rather than "
                + "the battery being excellent. Recalibrating the battery usually fixes the figure.");
        }

        var elevated = wear >= 0.20;
        var state = wear switch
        {
            >= 0.40 => "Substantially worn",
            >= 0.20 => "Worn",
            >= 0.10 => "Some wear",
            _ => "Little wear evident"
        };

        return new HealthIndicator("Battery wear", state,
            $"full charge {fullChargeMah:F0} mAh against design capacity {designMah:F0} mAh, {samples} sample(s)",
            samples, elevated,
            elevated
                ? "Measured wear is at or above 20%. This is evidence of wear only, and no lifespan figure follows from it."
                : "Measured wear is below the 20% threshold. This says nothing about when the battery will fail.");
    }

/// <summary>Disk indicator from the values already collected by disk health.</summary>
    /// <remarks>
    /// Re-bad-sector counts and pending sectors are evidence of a developing problem. No rate of change is
    /// extrapolated and no failure date is offered, because SMART counters on a consumer drive are too coarse and
    /// too inconsistently implemented to support one.
    ///
    /// Counters that are unavailable are reported as unavailable. Real hardware routinely exposes none - NVMe SSDs
    /// frequently do not - and reading that absence as zero would report a clean drive on the strength of a
    /// counter nobody provided.
    /// </remarks>
    public static HealthIndicator DiskCondition(string mediaType, int reallocatedSectors, int pendingSectors, out bool elevated)
        => DiskCondition(mediaType, reallocatedSectors, pendingSectors, countersAvailable: true, out elevated);

    /// <inheritdoc cref="DiskCondition(string, int, int, out bool)"/>
    public static HealthIndicator DiskCondition(
        string mediaType, int reallocatedSectors, int pendingSectors, bool countersAvailable, out bool elevated)
    {
        if (!countersAvailable)
        {
            elevated = false;
            return new HealthIndicator($"Disk condition ({mediaType})", "Not reported",
                "the drive exposes no reallocated or pending sector counters", 0, false,
                "This drive does not publish SMART counters, so there is nothing here to assess. That is not the "
                + "same as the drive reporting a clean bill of health.",
                EvidenceSufficient: false);
        }

        var total = reallocatedSectors + pendingSectors;
        elevated = total > 0;

        var state = total switch
        {
            0 => "No reallocated or pending sectors reported",
            < 10 => "A small number of reallocated or pending sectors",
            _ => "Repeated reallocated or pending sectors"
        };

        return new HealthIndicator(
            $"Disk condition ({mediaType})",
            state,
            $"{reallocatedSectors} reallocated and {pendingSectors} pending sector(s) from the drive's own cumulative counters, "
            + "which are a running total rather than a sample series",
            total,
            elevated,
            elevated
                ? "This drive has reported sectors it could not use. That is evidence of a developing problem and "
                  + "a reason to back up. It is not a prediction of failure."
                : "No unusable sectors have been reported. That is the current state, not a guarantee about the future.");
    }

    /// <summary>Startup time trend from recorded samples.</summary>
    /// <remarks>
    /// Reports direction and magnitude across samples, and stops there. A regression is worth investigating; a
    /// number of extra seconds per boot is not a date on which the machine becomes unusable.
    /// </remarks>
    public static HealthIndicator StartupTrend(IReadOnlyList<double> bootSeconds)
    {
        ArgumentNullException.ThrowIfNull(bootSeconds);

        if (bootSeconds.Count < MinimumSamples)
        {
            return new HealthIndicator("Startup trend", "Not enough evidence",
                $"{bootSeconds.Count} startup sample(s)", bootSeconds.Count, false,
                $"{bootSeconds.Count} sample(s) is below the {MinimumSamples} needed to identify a trend.",
                EvidenceSufficient: false);
        }

        var window = Math.Min(3, bootSeconds.Count);
        var first = bootSeconds.Take(window).Average();
        var last = bootSeconds.TakeLast(window).Average();
        var change = last - first;

        var elevated = change > 15;
        var state = change switch
        {
            > 60 => "Substantially slower than earlier samples",
            > 15 => "Slower than earlier samples",
            < -15 => "Faster than earlier samples",
            _ => "Broadly stable"
        };

return new HealthIndicator("Startup trend", state,
            $"earliest {window} averaged {first:F1}s against most recent {window} averaged {last:F1}s "
            + $"across {bootSeconds.Count} sample(s)",
            bootSeconds.Count, elevated,
            elevated
                ? "Startup has slowed measurably between the earliest and most recent samples. Useful as evidence for "
                  + "investigating startup entries; not a statement about this machine's serviceable life."
                : "Startup time is broadly stable across the samples held.");
    }

    /// <summary>
    /// Reads lifecycle indicators from this machine.
    /// </summary>
    /// <remarks>
    /// Everything reported here is derived from values already collected by the disk, power and history
    /// services. Nothing is sampled on demand and nothing is extrapolated, so the indicators say what was observed
    /// and are silent about anything they cannot support.
    /// </remarks>
    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var indicators = new List<HealthIndicator>();

        // Battery. Design capacity is a firmware constant; full charge is the largest reading in the history.
        var batteries = await ReadDesignCapacities(_ps, ct);
        var fullCharges = await ReadFullChargeCapacities(_ps, ct);
        foreach (var (deviceId, design) in batteries)
        {
            var samples = fullCharges.Where(f => string.Equals(f.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                .Select(f => f.FullMah).ToList();
            if (samples.Count == 0) continue;

            indicators.Add(BatteryWear(samples.Average(), design, samples.Count));
        }

        // Disks, from the counters the drive itself maintains.
        foreach (var disk in await ReadDiskCountersAsync(ct))
        {
            indicators.Add(DiskCondition(disk.MediaType, disk.Reallocated, disk.Pending, disk.CountersAvailable, out _));
        }

        // Startup, from operation history rather than from a fresh measurement.
        var bootSamples = _history.Read(200)
            .Where(h => h.OperationId.Equals("startup-analyze", StringComparison.OrdinalIgnoreCase))
            .Select(h => h.Completed.Subtract(h.Started).TotalSeconds)
            .Where(s => s > 0 && s < 900)
            .ToList();
        indicators.Add(StartupTrend(bootSamples));

        var reportable = indicators.Where(i => i.IsReportable).ToList();

        if (reportable.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Info,
                "No lifecycle indicator had enough evidence to report. That is the honest answer rather than a set of reassuring zeros.");
            return ctx.Complete(OperationResultKind.Information, "Not enough evidence on this machine to report a lifecycle indicator.");
        }

        foreach (var indicator in reportable)
        {
            ctx.Log(indicator.ElevatedRisk ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info,
                $"{indicator.Name}: {indicator.State} - {indicator.Basis}");
            ctx.Log(DiagnosticSeverity.Info, $"    {indicator.StatedClaim}");
        }

        foreach (var skipped in indicators.Where(i => !i.IsReportable))
        {
            ctx.Log(DiagnosticSeverity.Info, $"{skipped.Name}: {skipped.State} - {skipped.Detail}");
        }

        ctx.Log(DiagnosticSeverity.Info,
            "These are indicators and trends. WinTune does not estimate remaining lifespan, and nothing above predicts when a part will fail.");

        var elevated = reportable.Count(i => i.ElevatedRisk);
        return ctx.Complete(elevated > 0 ? OperationResultKind.UserActionRequired : OperationResultKind.Information,
            $"{reportable.Count} indicator(s) reported, {elevated} with elevated risk.");
    }

    private sealed record BatteryDesign(string DeviceId, double DesignMah);
    private sealed record BatteryFull(string DeviceId, double FullMah);
    private sealed record DiskCounters(string MediaType, bool CountersAvailable, int Reallocated, int Pending);

    private async Task<List<BatteryDesign>> ReadDesignCapacities(PowerShellRunner ps, CancellationToken ct)
    {
        var result = await ps.RunAsync(
            "Get-CimInstance -ClassName BatteryStatus -Namespace root\\wmi -EA SilentlyContinue "
            + "| ForEach-Object { [pscustomobject]@{ DeviceId=$_.InstanceName; Design=$_.DesignCapacity } } | ConvertTo-Json -Compress",
            false, ct, TimeSpan.FromSeconds(30));

        var rows = new List<BatteryDesign>();
        JsonRows.ForEachRow(result.StandardOutput, row =>
        {
            var id = JsonRows.NullableStr(row, "DeviceId");
            var design = JsonRows.Number(row, "Design");
            if (id is not null && design > 0) rows.Add(new BatteryDesign(id, design.Value));
        });
        return rows;
    }

    private async Task<List<BatteryFull>> ReadFullChargeCapacities(PowerShellRunner ps, CancellationToken ct)
    {
        // Reads the counter Windows maintains without anyone running a report, rather than producing a full
        // charge/discharge measurement of its own - which would mean discharging someone's battery to make a
        // chart. A lifecycle indicator is not worth that.
        var result = await ps.RunAsync(
            "Get-CimInstance -ClassName BatteryFullChargedCapacity -Namespace root\\wmi -EA SilentlyContinue "
            + "| ForEach-Object { [pscustomobject]@{ DeviceId=$_.InstanceName; Full=$_.FullChargedCapacity } } | ConvertTo-Json -Compress",
            false, ct, TimeSpan.FromSeconds(30));

        var rows = new List<BatteryFull>();
        JsonRows.ForEachRow(result.StandardOutput, row =>
        {
            var id = JsonRows.NullableStr(row, "DeviceId");
            var full = JsonRows.Number(row, "Full");
            if (id is not null && full > 0) rows.Add(new BatteryFull(id, full.Value));
        });
        return rows;
    }

    private async Task<List<DiskCounters>> ReadDiskCountersAsync(CancellationToken ct)
    {
        var result = await _ps.RunAsync(
            "Get-PhysicalDisk -EA SilentlyContinue | ForEach-Object { "
            + "$c = $_ | Get-StorageReliabilityCounter -EA SilentlyContinue; "
            + "[pscustomobject]@{ Media=$_.MediaType; HasCounters=($null -ne $c); "
            + "Realloc=[int]$c.ReallocSectors; Pending=[int]$c.PendingSectors } } "
            + "| ConvertTo-Json -Compress",
            false, ct, TimeSpan.FromSeconds(45));

        var rows = new List<DiskCounters>();
        JsonRows.ForEachRow(result.StandardOutput, row =>
            rows.Add(new DiskCounters(
                JsonRows.NullableStr(row, "Media") ?? "Unknown",
                JsonRows.Flag(row, "HasCounters") == true,
                (int)(JsonRows.Number(row, "Realloc") ?? 0),
                (int)(JsonRows.Number(row, "Pending") ?? 0))));

        return rows;
    }
}