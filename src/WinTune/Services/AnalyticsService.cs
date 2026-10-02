using System.Globalization;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>Which way a metric has been moving.</summary>
public enum TrendDirection
{
    /// <summary>Not enough history to say.</summary>
    Unknown = 0,

    /// <summary>Rising.</summary>
    Rising = 1,

    /// <summary>Falling.</summary>
    Falling = 2,

    /// <summary>Effectively flat.</summary>
    Flat = 3
}

/// <summary>A metric's direction over a period, with the evidence.</summary>
public sealed record MetricTrend(
    string Metric,
    TrendDirection Direction,
    double SlopePerDay,
    double First,
    double Last,
    int SampleCount,
    string Unit,
    string Statement)
{
    /// <summary>
    /// True when the metric is moving in the direction that is worse, not merely moving.
    /// </summary>
    /// <remarks>
    /// Direction alone is not a verdict, and the two directions are not symmetric. CPU utilisation rising is a
    /// concern; available memory rising is good news, and available memory falling is a concern. Each metric
    /// therefore declares which way is bad, because inferring "lower is better" from a unit name is how a
    /// memory metric ends up reported backwards.
    /// </remarks>
    public bool IsConcerning => Direction switch
    {
        TrendDirection.Rising => BadWhenRising(Metric),
        TrendDirection.Falling => BadWhenFalling(Metric),
        _ => false
    };

    /// <summary>Metrics where a rise is the undesirable direction.</summary>
    /// <remarks>
    /// Matched on the words the real metric names actually use. "Memory in use" is the name Windows reports and
    /// does not contain "used", so a list built from the obvious phrasing silently exempts the one metric most
    /// likely to matter.
    /// </remarks>
    internal static bool BadWhenRising(string metric) =>
        metric.Contains("used", StringComparison.OrdinalIgnoreCase)
     || metric.Contains("in use", StringComparison.OrdinalIgnoreCase)
     || metric.Contains("latency", StringComparison.OrdinalIgnoreCase)
     || metric.Contains("time", StringComparison.OrdinalIgnoreCase)     // boot time
     || metric.Contains("error", StringComparison.OrdinalIgnoreCase)
     || metric.Contains("fault", StringComparison.OrdinalIgnoreCase)
     || metric.Equals("heap", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Metrics where a fall is the undesirable direction: the "headroom" figures.
    /// </summary>
    /// <remarks>
    /// Free memory and free disk falling is the thing a user actually runs out of. Treating only the rising
    /// direction as bad made the report flag high memory use and ignore free memory dropping, which is the same
    /// problem stated the other way round.
    /// </remarks>
    internal static bool BadWhenFalling(string metric) =>
        metric.Contains("free", StringComparison.OrdinalIgnoreCase)
     || metric.Contains("available", StringComparison.OrdinalIgnoreCase)
     || metric.Contains("headroom", StringComparison.OrdinalIgnoreCase)
     || metric.Contains("idle", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One event that has happened more than once, grouped by what repeats.</summary>
public sealed record RecurringFault(string Signature, int Occurrences, DateTimeOffset First, DateTimeOffset MostRecent, string Meaning, IReadOnlyList<string> Examples)
{
    public TimeSpan Span => MostRecent - First;

    public string Summary => $"{Occurrences} occurrence(s) over {Span.TotalDays:F1} day(s): {Meaning}";
}

/// <summary>How a volume's free space has moved.</summary>
/// <remarks>
/// There is deliberately no "days until full". A run rate taken from a handful of samples projects a date that
/// is wrong the moment the user deletes something large, and a confident wrong date is exactly the kind of claim
/// this product does not make. The measured change per day is stated instead, and the reader can compare it
/// against what they know they are about to install.
/// </remarks>
public sealed record StorageGrowth(string DriveLetter, long FirstFreeBytes, long LastFreeBytes, int SampleCount, string Statement)
{
    public long ChangeBytes => LastFreeBytes - FirstFreeBytes;

    public bool IsShrinking => ChangeBytes < 0;
}

/// <summary>Everything the analytics pass produced.</summary>
public sealed record AnalyticsReport(
    IReadOnlyList<MetricTrend> Trends,
    IReadOnlyList<RecurringFault> RecurringFaults,
    IReadOnlyList<StorageGrowth> StorageGrowth,
    int MetricSampleCount,
    int DaysOfHistory,
    IReadOnlyList<string> NotAvailable)
{
    public bool HasConcerns => Trends.Any(t => t.IsConcerning) || RecurringFaults.Count > 0;

    public string Summary => MetricSampleCount == 0 && NotAvailable.Count > 0
        ? $"No trend data: {string.Join("; ", NotAvailable)}."
        : $"{MetricSampleCount} metric sample(s) over {DaysOfHistory} day(s), {Trends.Count} trend(s), {RecurringFaults.Count} recurring fault(s).";
}

/// <summary>
/// Trend charts, recurring-error detection and storage growth.
/// </summary>
/// <remarks>
/// Read-only, and built on data the product has already collected rather than new collection, so it costs
/// nothing to run.
/// <para>
/// <b>A trend is a direction, not a forecast.</b> The output says which way a metric has moved and by how much
/// per day. It does not project a future value, because a linear extrapolation of, say, free space over a week
/// of samples produces a confident date that is wrong the moment the user deletes something large. Where a
/// simple run-rate is stated it is labelled as a run rate.
/// </para>
/// <para>
/// <b>Recurring is not serious.</b> A fault that repeats is worth surfacing with its count and span; whether it
/// matters is for the person who knows the machine. Nothing here calls anything an intrusion or a failure.
/// </para>
/// </remarks>
public sealed class AnalyticsService
{
    /// <summary>Minimum samples before a direction is claimed at all.</summary>
    internal const int MinSamplesForTrend = 3;

    /// <summary>
    /// Minimum elapsed time before a per-day rate is stated.
    /// </summary>
    /// <remarks>
    /// Four snapshots taken during a single diagnostic run are four samples seconds apart. Dividing their
    /// difference by that span and multiplying by 86400 produces a figure in the gigabytes per day, and the
    /// direction it implies is noise rather than a trend - a "Free RAM: rising" line while free memory fell is
    /// exactly what that produces. Below this span the direction is Unknown and the reason is given.
    /// </remarks>
    internal static readonly TimeSpan MinSpanForTrend = TimeSpan.FromHours(1);

    /// <summary>A day-over-day change smaller than this is treated as flat.</summary>
    internal const double FlatThresholdPerDay = 0.5;

    private readonly BenchmarkService _benchmarks;
    private readonly HistoryService _history;
    private readonly JsonlLogger _logger;

    public AnalyticsService(BenchmarkService benchmarks, HistoryService history, JsonlLogger logger)
    {
        _benchmarks = benchmarks;
        _history = history;
        _logger = logger;
    }

    /// <summary>Reports trends, recurring faults and storage growth.</summary>
    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        foreach (var notAvailable in report.NotAvailable)
            ctx.Log(DiagnosticSeverity.Info, $"Not available: {notAvailable}");

        foreach (var trend in report.Trends.Where(t => t.SampleCount > 0))
        {
            ctx.Log(DiagnosticSeverity.Info, $"{trend.Metric}: {trend.Statement}");
        }

        foreach (var trend in report.Trends.Where(t => t.IsConcerning))
        {
            ctx.Find(DiagnosticSeverity.Warning, $"{trend.Metric} is rising",
                $"{trend.Statement} This is a direction measured from recorded snapshots, not a forecast.",
                "Capture more snapshots to firm the trend up, and check what changed around the time it started rising.");
        }

        foreach (var fault in report.RecurringFaults)
        {
            ctx.Find(DiagnosticSeverity.Info, $"Repeated {fault.Occurrences} time(s): {fault.Signature}",
                $"{fault.Meaning} Span {fault.Span.TotalDays:F1} day(s), first on {fault.First.ToLocalTime():yyyy-MM-dd}, most recently on {fault.MostRecent.ToLocalTime():yyyy-MM-dd}.",
                "A repeating fault is worth knowing about; whether it matters depends on what it is. WinTune reports the pattern and leaves the judgement to you.");
        }

        foreach (var growth in report.StorageGrowth.Where(g => g.IsShrinking))
        {
            ctx.Find(DiagnosticSeverity.Warning, $"{growth.DriveLetter} is losing free space",
                growth.Statement,
                "A run rate from the samples taken, not a prediction of when the drive will be full.");
        }

        return ctx.Complete(
            report.HasConcerns ? OperationResultKind.UserActionRequired : OperationResultKind.Information,
            report.Summary);
    }

    /// <summary>Reads the analytics.</summary>
    public async Task<AnalyticsReport> ReadAsync(CancellationToken ct = default)
    {
        var notAvailable = new List<string>();
        var snapshots = _benchmarks.ReadSaved(200);
        var trends = BuildTrends(snapshots);

        var history = _history.Read(1000);
        var faults = DetectRecurringFaults(history);

        var growth = BuildStorageGrowth(snapshots);

        var days = snapshots.Count == 0
            ? 0
            : (int)Math.Round((snapshots.Max(s => s.Captured) - snapshots.Min(s => s.Captured)).TotalDays);

        if (snapshots.Count == 0)
            notAvailable.Add("no benchmark snapshots have been captured, so no metric trend can be computed");
        if (history.Count == 0)
            notAvailable.Add("no operation history exists yet, so no recurring fault can be detected");

        return new AnalyticsReport(trends, faults, growth,
            snapshots.Sum(s => s.Metrics.Count), days, notAvailable);
    }

    // --- Trends ------------------------------------------------------------

    /// <summary>
    /// Builds a trend per metric.
    /// </summary>
    /// <remarks>
    /// The direction uses the robust estimator in <see cref="SlopePerDay"/> rather than a fitted line, because
    /// a machine-health trend should not be decided by its worst sample. Below <see cref="MinSamplesForTrend"/>
    /// samples the direction is Unknown rather than guessed, and the sample count is stated so the reader can
    /// see why.
    /// </remarks>
    internal static IReadOnlyList<MetricTrend> BuildTrends(IReadOnlyList<BenchmarkSnapshot> snapshots)
    {
        var trends = new List<MetricTrend>();
        if (snapshots.Count == 0) return trends;

        var ordered = snapshots.OrderBy(s => s.Captured).ToList();
        foreach (var group in ordered
                     .SelectMany(s => s.Metrics.Select(m => (At: s.Captured, Metric: m)))
                     .GroupBy(x => x.Metric.Name, StringComparer.OrdinalIgnoreCase))
        {
            var samples = group.OrderBy(x => x.At).ToList();
            if (samples.Count == 0) continue;

            var first = samples[0].Metric.Value;
            var last = samples[^1].Metric.Value;
            var unit = samples[0].Metric.Unit ?? string.Empty;
            var span = samples[^1].At - samples[0].At;

            // Both gates must pass before any rate or direction is claimed: enough samples, and enough elapsed
            // time for a per-day figure to mean anything.
            var enoughSamples = samples.Count >= MinSamplesForTrend;
            var enoughTime = span >= MinSpanForTrend;
            var slope = enoughSamples && enoughTime
                ? SlopePerDay(samples.Select(x => x.At).ToList(), samples.Select(x => x.Metric.Value).ToList())
                : 0;

            var direction = !enoughSamples || !enoughTime
                ? TrendDirection.Unknown
                : Math.Abs(slope) <= FlatThresholdPerDay
                    ? TrendDirection.Flat
                    : slope > 0 ? TrendDirection.Rising : TrendDirection.Falling;

            trends.Add(new MetricTrend(
                group.Key, direction, Math.Round(slope, 3), first, last, samples.Count, unit,
                Describe(group.Key, direction, slope, first, last, samples.Count, unit, enoughSamples, enoughTime, span)));
        }
        return trends.OrderBy(t => t.Metric, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The median of all pairwise slopes — the Theil–Sen estimator — in units per day.
    /// </summary>
    /// <remarks>
    /// Least squares was tried first and rejected: it is not robust. A single outlying snapshot drags the
    /// fitted slope harder than comparing first to last, so "20, 22, 21, 95, 23" gave 7.9 per day against a
    /// true trend of roughly zero. A median of pairwise slopes is unmoved by up to half the samples being
    /// wrong, which is the property a machine-health trend actually needs.
    /// <para>
    /// The x axis is days since the first sample, so the result is per day rather than per tick. A single
    /// sample, or several sharing one instant, yields 0 rather than a division by zero.
    /// </para>
    /// </remarks>
    internal static double SlopePerDay(IReadOnlyList<DateTimeOffset> times, IReadOnlyList<double> values)
    {
        if (times.Count != values.Count || times.Count < 2) return 0;
        var t0 = times[0];
        var slopes = new List<double>(times.Count * (times.Count - 1) / 2);

        for (var i = 0; i < times.Count - 1; i++)
        {
            for (var j = i + 1; j < times.Count; j++)
            {
                var days = (times[j] - t0).TotalDays - (times[i] - t0).TotalDays;
                if (days <= 0) continue;   // Two samples at the same instant carry no direction.
                slopes.Add((values[j] - values[i]) / days);
            }
        }

        if (slopes.Count == 0) return 0;
        slopes.Sort();
        var mid = slopes.Count / 2;
        return slopes.Count % 2 == 1
            ? slopes[mid]
            : (slopes[mid - 1] + slopes[mid]) / 2;
    }

    private static string Describe(string metric, TrendDirection direction, double slope, double first, double last, int samples, string unit,
        bool enoughSamples, bool enoughTime, TimeSpan span) => direction switch
    {
        TrendDirection.Unknown when !enoughSamples =>
            $"only {samples} sample(s) recorded, which is too few to call a direction ({Format(first, unit)} to {Format(last, unit)}).",
        TrendDirection.Unknown =>
            $"{samples} sample(s) recorded but only {DescribeSpan(span)} apart, which is too short to express as a rate per day. Capture snapshots hours apart for a meaningful trend.",
        TrendDirection.Flat => $"flat at about {Format(last, unit)} across {samples} sample(s) over {DescribeSpan(span)}.",
        _ => $"{FormatSlope(Math.Abs(slope), unit)} per day, from {Format(first, unit)} to {Format(last, unit)} across {samples} sample(s) over {DescribeSpan(span)}."
    };

    private static string DescribeSpan(TimeSpan span) => span.TotalHours >= 1
        ? $"{span.TotalHours:F1} hour(s)"
        : $"{span.TotalMinutes:F0} minute(s)";

    /// <summary>Formats a per-day rate. Bytes are shown scaled, because "46116.87 bytes per day" is unreadable.</summary>
    private static string FormatSlope(double perDay, string unit) =>
        unit.Contains("byte", StringComparison.OrdinalIgnoreCase)
            ? CleanupService.FormatBytes((long)Math.Abs(perDay))
            : $"{Math.Abs(perDay):F2} {unit}";

    private static string Format(double value, string unit) =>
        string.IsNullOrEmpty(unit)
            ? value.ToString("F1", CultureInfo.InvariantCulture)
            : unit.Contains("byte", StringComparison.OrdinalIgnoreCase)
                ? CleanupService.FormatBytes((long)value)
                : $"{value:F1} {unit}";

    // --- Recurring faults --------------------------------------------------

    /// <summary>
    /// Groups repeated findings into a recurring-fault report.
    /// </summary>
    /// <remarks>
    /// Grouped on a signature of provider and event id rather than the message text, because the text of an
    /// event log entry routinely contains a timestamp, a path or a device address that changes every time. Using
    /// the message would produce a new "unique" fault per occurrence and detect nothing.
    /// <para>
    /// Only findings that appeared more than once are reported, because a single occurrence of anything is not a
    /// pattern.
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<RecurringFault> DetectRecurringFaults(IReadOnlyList<OperationHistoryEntry> history)
    {
        if (history.Count == 0) return [];

        var candidates = history
            // History records a result kind rather than a severity. Only outcomes representing something going
            // wrong are candidates; a completed operation repeating is a pattern, not a fault.
            .Where(e => e.Result is OperationResultKind.Failed or OperationResultKind.PartialSuccess)
            .Select(e => (Signature: Signature(e.Name), Entry: e))
            .Where(x => x.Signature.Length > 0)
            .GroupBy(x => x.Signature, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .OrderByDescending(g => g.Count())
            .Take(20)
            .ToList();

        return candidates
            .Select(g =>
            {
                var times = g.Select(x => x.Entry.Started).OrderBy(t => t).ToList();
                return new RecurringFault(
                    g.Key, g.Count(), times[0], times[^1],
                    $"a finding with this signature was recorded {g.Count()} time(s).",
                    g.Select(x => x.Entry.Summary.Length > 100 ? x.Entry.Summary[..97] + "..." : x.Entry.Summary).Distinct().Take(3).ToList());
            })
            .ToList();
    }

    /// <summary>
    /// Derives a stable signature from a finding title.
    /// </summary>
    /// <remarks>
    /// Numbers, paths and quoted strings are replaced with a placeholder so the same fault keeps the same
    /// signature across occurrences. Without this, every occurrence with a different path or id would look
    /// unique and the recurring-fault report would be empty on a machine with a genuinely repeating fault.
    /// </remarks>
    internal static string Signature(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;
        var text = title.Trim().ToLowerInvariant();

        text = System.Text.RegularExpressions.Regex.Replace(text, @"\b0x[0-9a-f]+\b", "#");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\b\d+\b", "#");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"[a-z]:\\[^\s]*", "#");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\\[\w\-. ]+\\", "\\#\\");
        text = System.Text.RegularExpressions.Regex.Replace(text, "\"[^\"]*\"", "\"#\"");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");
        return text.Trim();
    }

    // --- Storage growth ----------------------------------------------------

    /// <summary>Builds the free-space trend per volume letter.</summary>
    internal static IReadOnlyList<StorageGrowth> BuildStorageGrowth(IReadOnlyList<BenchmarkSnapshot> snapshots)
    {
        var result = new List<StorageGrowth>();
        if (snapshots.Count < MinSamplesForTrend) return result;

        // Only snapshots that recorded a drive letter per volume can be compared over time. The metric names
        // differ between snapshot kinds, so each is looked up by name rather than by position.
        var byLetter = new Dictionary<string, List<(DateTimeOffset At, long Free)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var snapshot in snapshots.OrderBy(s => s.Captured))
        {
            foreach (var metric in snapshot.Metrics.Where(m => m.Name.Contains("free", StringComparison.OrdinalIgnoreCase)))
            {
                var letter = metric.Name.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
                if (letter is not { Length: 1 }) continue;
                if (!byLetter.TryGetValue(letter, out var list)) byLetter[letter] = list = [];
                list.Add((snapshot.Captured, (long)metric.Value));
            }
        }

        foreach (var (letter, samples) in byLetter.Where(kv => kv.Value.Count >= MinSamplesForTrend))
        {
            var first = samples[0].Free;
            var last = samples[^1].Free;
            var days = (samples[^1].At - samples[0].At).TotalDays;
            var changePerDay = days > 0 ? (last - first) / days : 0;

            result.Add(new StorageGrowth(
                letter, first, last, samples.Count,
                $"{CleanupService.FormatBytes(first)} free on {samples[0].At.ToLocalTime():yyyy-MM-dd}, " +
                $"{CleanupService.FormatBytes(last)} on {samples[^1].At.ToLocalTime():yyyy-MM-dd}" +
                (days > 0 ? $" — a run rate of {CleanupService.FormatBytes(Math.Abs((long)changePerDay))} per day." : " over a single day of history.")));
        }
        return result;
    }
}
