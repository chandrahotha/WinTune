using System.Globalization;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Services;

/// <summary>One metric tracked across the machine's own history.</summary>
public sealed record MetricSeries(
    string Name,
    string Unit,
    IReadOnlyList<MetricPoint> Points)
{
    public int Count => Points.Count;
    public double Latest => Points.Count == 0 ? 0 : Points[^1].Value;
    public double Minimum => Points.Count == 0 ? 0 : Points.Min(p => p.Value);
    public double Maximum => Points.Count == 0 ? 0 : Points.Max(p => p.Value);
    public double Mean => Points.Count == 0 ? 0 : Points.Average(p => p.Value);

    /// <summary>
    /// Population standard deviation (dividing by n).
    /// </summary>
    /// <remarks>
    /// The earlier implementation used the sample form, n-1. For a baseline the series <em>is</em> the whole
    /// population of this machine's observed behaviour, not a draw from a larger one, so the population form is
    /// the correct estimator: on eight samples it differs by about 7%, which is enough to shift a borderline
    /// reading across the anomaly threshold. A single point still returns 0 rather than NaN.
    /// </remarks>
    public double StandardDeviation
    {
        get
        {
            if (Points.Count == 0) return 0;
            var mean = Mean;
            var sumSquares = Points.Sum(p => (p.Value - mean) * (p.Value - mean));
            return Math.Sqrt(sumSquares / Points.Count);
        }
    }

    /// <summary>
    /// The values a normal machine would show: the middle 90% of observed history.
    /// </summary>
    public (double Low, double High) NormalBand
    {
        get
        {
            var sorted = Points.Select(p => p.Value).OrderBy(v => v).ToList();
            if (sorted.Count == 0) return (0, 0);
            // Too few samples to estimate a percentile: report the observed extremes rather than implying a
            // distribution. With 4 points a 5th/95th percentile is effectively the min and max anyway.
            if (sorted.Count < 4) return (sorted[0], sorted[^1]);
            var lowIndex = Math.Clamp((int)Math.Floor(sorted.Count * 0.05), 0, sorted.Count - 1);
            var highIndex = Math.Clamp((int)Math.Ceiling(sorted.Count * 0.95) - 1, 0, sorted.Count - 1);
            return (sorted[lowIndex], sorted[highIndex]);
        }
    }

    /// <summary>
    /// Least-squares slope per day: how much the metric moves, per day, in the direction time passes.
    /// </summary>
    /// <remarks>
    /// The x axis is elapsed days since the oldest point, so a rising series yields a positive slope and no
    /// sign flip is needed — the earlier age-based formulation inverted the sign and reported a rising metric
    /// as falling. Time rather than sample index matters because gaps are normal: weekly and twice-hourly
    /// snapshots must not produce the same "trend". Two points taken at the same instant have no time base,
    /// so the slope is reported as zero rather than inferred.
    /// </remarks>
    public double SlopePerDay
    {
        get
        {
            if (Points.Count < 2) return 0;
            // Sorted defensively: the x axis is derived from elapsed time, so an out-of-order series would
            // silently produce a wrong slope rather than an obvious error.
            var ordered = Points.OrderBy(p => p.At).ToList();
            var oldest = ordered[0].At;
            var xs = ordered.Select(p => (p.At - oldest).TotalDays).ToArray();
            var ys = Points.Select(p => p.Value).ToArray();
            var meanX = xs.Average();
            var meanY = ys.Average();
            var denominator = xs.Sum(x => (x - meanX) * (x - meanX));
            if (Math.Abs(denominator) < 1e-12) return 0;
            var numerator = 0d;
            for (var i = 0; i < xs.Length; i++) numerator += (xs[i] - meanX) * (ordered[i].Value - meanY);
            return numerator / denominator;
        }
    }
}

public sealed record MetricPoint(DateTimeOffset At, double Value);

/// <summary>How a current reading compares with this machine's own history.</summary>
public enum AnomalyVerdict { Unknown, Normal, Elevated, Depressed, Trending, Volatile }

/// <summary>One anomaly assessment against the machine's baseline.</summary>
public sealed record AnomalyFinding(
    string Metric,
    string Unit,
    double Current,
    double Mean,
    string Verdict,
    double DeviationSigma,
    string Explanation);

/// <summary>The full baseline report for a machine.</summary>
public sealed record BaselineReport(
    DateTimeOffset GeneratedUtc,
    int SnapshotCount,
    int DaysOfHistory,
    IReadOnlyList<MetricSeries> Series,
    IReadOnlyList<AnomalyFinding> Anomalies,
    IReadOnlyList<string> InsufficientHistory)
{
    public bool HasAnomalies => Anomalies.Count > 0;
    public string Summary => SnapshotCount == 0
        ? "No benchmark snapshots have been recorded yet. Capture one to start building this machine's baseline."
        : $"Baseline from {SnapshotCount} snapshot(s) over {DaysOfHistory} day(s): {Anomalies.Count} anomaly/anomalies detected.";
}

/// <summary>
/// Performance baselines and anomaly detection for a single machine.
/// </summary>
/// <remarks>
/// The earlier benchmark feature only compared the two most recent snapshots, which is a diff, not a baseline:
/// it cannot tell a machine that has always had 60 GB free from one that has just lost 60 GB, and it cannot
/// show a trend. This service keeps a rolling history and judges each reading against what *this* machine has
/// actually looked like.
/// <para>
/// Every threshold is derived from observed history rather than a hard-coded constant, because the absolute
/// numbers are meaningless across hardware: 40% memory on a 8 GB laptop and a 64 GB workstation are different
/// events. With too little history the service says so and reports nothing rather than inventing a normal range
/// from two samples.
/// </para>
/// </remarks>
public sealed class BaselineService
{
    /// <summary>Below this many snapshots no deviation claim is made, however different the numbers look.</summary>
    internal const int MinimumSnapshotsForAnomaly = 5;

    /// <summary>Below this many days of spread a slope is noise, not a trend.</summary>
    internal const double MinimumDaysForTrend = 2.0;

    /// <summary>Absolute z-score at which a reading is reported as an anomaly.</summary>
    internal const double AnomalySigma = 3.0;

    /// <summary>Relative daily change that counts as a trend, as a fraction of the series mean.</summary>
    internal const double TrendFractionPerDay = 0.01;

    private readonly BenchmarkService _benchmarks;
    private readonly ProLicensingService _license;
    private readonly JsonlLogger _logger;

    public BaselineService(BenchmarkService benchmarks, ProLicensingService license, JsonlLogger logger)
    {
        _benchmarks = benchmarks;
        _license = license;
        _logger = logger;
    }

    /// <summary>Captures a snapshot, stores it, and reports anomalies against the resulting history.</summary>
    public async Task<OperationResult> CaptureAndAssessAsync(OperationContext ctx, CancellationToken ct = default)
    {
        if (!_license.IsUnlocked(ProTier.Pro, out var gate))
        {
            ctx.Find(DiagnosticSeverity.Warning, "Pro feature", gate, "Performance baselines are a Pro feature.");
            return ctx.Complete(OperationResultKind.UserActionRequired, gate);
        }

        var snapshot = await _benchmarks.CaptureAsync($"baseline-{DateTime.Now:yyyyMMdd-HHmmss}", ct);
        _benchmarks.Save(snapshot);
        ctx.Step($"Snapshot recorded with {snapshot.Metrics.Count} metric(s).");

        var history = _benchmarks.ReadSaved(200);
        var report = Analyze(history);

        foreach (var anomaly in report.Anomalies)
            ctx.Find(DiagnosticSeverity.Warning, anomaly.Metric, anomaly.Explanation);

        foreach (var metric in report.InsufficientHistory)
            ctx.Log(DiagnosticSeverity.Info, $"{metric}: not enough history yet to judge.");

        foreach (var series in report.Series.Where(s => s.Count >= 2))
        {
            var slope = series.SlopePerDay;
            if (Math.Abs(slope) > 1e-9)
                ctx.Log(DiagnosticSeverity.Info, $"{series.Name}: {slope.ToString("0.###", CultureInfo.InvariantCulture)} {series.Unit}/day over {series.Count} sample(s).");
        }

        return ctx.Complete(
            report.HasAnomalies ? OperationResultKind.UserActionRequired : OperationResultKind.Information,
            report.Summary);
    }

    /// <summary>Assesses the current state without recording a new snapshot.</summary>
    public async Task<OperationResult> AssessAsync(OperationContext ctx, CancellationToken ct = default)
    {
        if (!_license.IsUnlocked(ProTier.Pro, out var gate))
        {
            ctx.Find(DiagnosticSeverity.Warning, "Pro feature", gate, "Performance baselines are a Pro feature.");
            return ctx.Complete(OperationResultKind.UserActionRequired, gate);
        }
        var snapshot = await _benchmarks.CaptureAsync("assessment", ct);
        var report = Analyze(_benchmarks.ReadSaved(200), snapshot);
        foreach (var anomaly in report.Anomalies)
            ctx.Find(DiagnosticSeverity.Warning, anomaly.Metric, anomaly.Explanation);
        return ctx.Complete(report.HasAnomalies ? OperationResultKind.UserActionRequired : OperationResultKind.Information, report.Summary);
    }

    /// <summary>
    /// Builds the baseline report. Pure, so the statistics can be asserted without touching Windows or disk.
    /// </summary>
    /// <param name="history">Recorded snapshots, any order; they are sorted internally.</param>
    /// <param name="current">
    /// An optional live reading to judge. When supplied it is appended for analysis but is not treated as
    /// part of the established baseline, so a single spike cannot widen the band that should catch it.
    /// </param>
    public static BaselineReport Analyze(IReadOnlyList<BenchmarkSnapshot> history, BenchmarkSnapshot? current = null)
    {
        var ordered = history.OrderBy(s => s.Captured).ToList();
        var now = current?.Captured ?? DateTimeOffset.Now;

        // A machine's own recent history is the baseline. Anything older than this is pruned, which bounds both
        // the work and the influence of conditions that no longer apply.
        var windowed = ordered
            .Where(s => now - s.Captured <= TimeSpan.FromDays(BaselineWindowDays))
            .ToList();

        // The live reading is carried in the series so it can be judged, but it is not part of the baseline
        // window: a single spike must not widen the distribution that is meant to catch it.
        var seriesSource = current is null ? windowed : [.. windowed, current];
        var baselineCount = windowed.Count;
        var daysOfHistory = windowed.Count < 2
            ? 0
            : (int)Math.Round((windowed[^1].Captured - windowed[0].Captured).TotalDays);

        var series = BuildSeries(seriesSource, windowed, out var insufficient);

        var anomalies = current is null
            ? []
            : DetectAnomalies(series, current, daysOfHistory, insufficient);

        return new BaselineReport(now, baselineCount, daysOfHistory, series, anomalies, insufficient.Distinct().ToList());
    }

    internal const int BaselineWindowDays = 90;

    private static List<MetricSeries> BuildSeries(
        IReadOnlyList<BenchmarkSnapshot> all,
        IReadOnlyList<BenchmarkSnapshot> baseline,
        out HashSet<string> insufficient)
    {
        insufficient = [];
        var series = new List<MetricSeries>();
        var names = all.SelectMany(s => s.Metrics.Select(m => m.Name)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.Ordinal);
        foreach (var name in names)
        {
            var points = new List<MetricPoint>();
            string unit = "";
            foreach (var snapshot in all)
            {
                var metric = snapshot.Metrics.FirstOrDefault(m => m.Name == name);
                if (metric is null) continue;
                if (unit.Length == 0) unit = metric.Unit;
                points.Add(new MetricPoint(snapshot.Captured, metric.Value));
            }
            if (points.Count == 0) continue;
            points.Sort((a, b) => a.At.CompareTo(b.At));
            if (baseline.Count < MinimumSnapshotsForAnomaly) insufficient.Add(name);
            series.Add(new MetricSeries(name, unit, points));
        }
        return series;
    }

    /// <summary>
    /// Judges each live reading against the machine's own distribution.
    /// </summary>
    /// <remarks>
    /// A z-score alone is not enough, because a series that drifts steadily never produces a large z-score
    /// until the end. A sustained daily slope is therefore reported as its own verdict. A metric with too
    /// little history is listed as insufficient rather than being judged.
    /// </remarks>
    internal static List<AnomalyFinding> DetectAnomalies(
        IReadOnlyList<MetricSeries> series,
        BenchmarkSnapshot current,
        int daysOfHistory,
        HashSet<string> insufficient)
    {
        var findings = new List<AnomalyFinding>();
        foreach (var s in series)
        {
            var reading = current.Metrics.FirstOrDefault(m => m.Name == s.Name);
            if (reading is null) continue;

            // Judge against established history only. The live reading must be excluded, or a single spike
            // would widen the very band that is supposed to catch it. Excluded by timestamp, because the
            // Assess path may reuse a value that happens to equal a historical one.
            var baselinePoints = s.Points.Where(p => p.At != current.Captured).ToList();
            if (insufficient.Contains(s.Name) || baselinePoints.Count < MinimumSnapshotsForAnomaly - 1)
                continue;

            var baseline = new MetricSeries(s.Name, s.Unit, baselinePoints);
            var sigma = baseline.StandardDeviation;
            var mean = baseline.Mean;
            var value = reading.Value;

            var (low, high) = baseline.NormalBand;
            // With zero spread the z-score is undefined, so a finite sentinel is used and the verdict is
            // decided by the range check below. The sentinel is never surfaced as a number to the user.
            var deviation = sigma > 1e-9
                ? (value - mean) / sigma
                : (value < low || value > high) ? 5.0 : 0.0;

            var spread = Math.Max(Math.Abs(mean), 1e-9);
            var slope = baseline.SlopePerDay;
            var dailyFraction = Math.Abs(slope) / spread;

            // A series with no spread at all (every sample identical) has a degenerate band: low == high, so
            // "outside the range" would be true for any change at all. Treat such a series as having no
            // meaningful band and fall through to the z-score branch, which is also 0, so it reports Normal
            // rather than inventing an anomaly out of a single different reading.
            var degenerate = baselinePoints.Count == 0 || baseline.Minimum == baseline.Maximum;
            var outsideRange = !degenerate && (value > high || value < low);

            AnomalyVerdict verdict;
            string explanation;
            if (outsideRange && sigma > 1e-9 && Math.Abs(deviation) >= AnomalySigma)
            {
                verdict = value > mean ? AnomalyVerdict.Elevated : AnomalyVerdict.Depressed;
                explanation = $"{s.Name} is {value:N1} {s.Unit}, which is {Math.Abs(deviation):0.#} standard deviations from this machine's usual {mean:N1} {s.Unit} (usual range {low:N1}–{high:N1}).";
            }
            else if (outsideRange)
            {
                verdict = value > high ? AnomalyVerdict.Elevated : AnomalyVerdict.Depressed;
                explanation = $"{s.Name} is {value:N1} {s.Unit}, outside this machine's usual range of {low:N1}–{high:N1} {s.Unit}.";
            }
            else if (daysOfHistory >= MinimumDaysForTrend && dailyFraction >= TrendFractionPerDay)
            {
                verdict = AnomalyVerdict.Trending;
                var direction = slope > 0 ? "rising" : "falling";
                explanation = $"{s.Name} has been {direction} by about {Math.Abs(slope):N2} {s.Unit} per day for {daysOfHistory} day(s), against a usual {mean:N1} {s.Unit}.";
            }
            else if (sigma > 1e-9 && Math.Abs(deviation) >= AnomalySigma)
            {
                verdict = value > mean ? AnomalyVerdict.Elevated : AnomalyVerdict.Depressed;
                explanation = $"{s.Name} is {value:N1} {s.Unit}, {Math.Abs(deviation):0.#} standard deviations from the usual {mean:N1} {s.Unit}.";
            }
            else if (degenerate)
            {
                // Every historical sample is the same number, so there is no distribution to deviate from.
                // Saying "Normal" is the honest answer; a z-score of 0/0 would otherwise become an infinity.
                verdict = AnomalyVerdict.Normal;
                explanation = $"{s.Name} has been a constant {mean:N1} {s.Unit} across {baselinePoints.Count} sample(s), so no deviation can be established. "
                    + "The reading differs from that constant, which is worth watching on the next capture.";
            }
            else
            {
                verdict = AnomalyVerdict.Normal;
                explanation = $"{s.Name} is {value:N1} {s.Unit}, within this machine's usual {low:N1}–{high:N1} {s.Unit}.";
            }

            findings.Add(new AnomalyFinding(s.Name, s.Unit, value, mean, verdict.ToString(), degenerate ? 0 : deviation, explanation));
        }
        return findings;
    }

    /// <summary>Renders the baseline as a report file next to the operation reports.</summary>
    public OperationResult Export(BaselineReport report, string directory)
    {
        var ctx = new OperationContext("Export performance baseline", _logger);
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"WinTune-Baseline-{report.GeneratedUtc:yyyyMMdd-HHmmss}.json");
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            ctx.Find(DiagnosticSeverity.Success, "Baseline exported", $"{report.SnapshotCount} snapshot(s) written to {path}.");
            return ctx.Complete(OperationResultKind.Completed, "Performance baseline exported.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ctx.Find(DiagnosticSeverity.Error, "Baseline not exported", ex.Message);
            return ctx.Complete(OperationResultKind.Failed, $"The baseline could not be exported: {ex.Message}");
        }
    }
}