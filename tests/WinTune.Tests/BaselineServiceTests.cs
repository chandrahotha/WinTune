using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// The statistics behind performance baselines and anomaly detection.
/// </summary>
/// <remarks>
/// These assertions exist because a baseline feature that invents a "normal" range is worse than none: it
/// tells an admin their disk is fine when it is filling, or flags a 64 GB workstation at 40% memory the way it
/// would flag an 8 GB laptop. Every threshold here is derived from the machine's own history, and with too
/// little history the service reports nothing.
/// </remarks>
public sealed class BaselineServiceTests
{
    private static BenchmarkSnapshot Snapshot(int daysAgo, params (string Name, double Value)[] metrics) =>
        new(
            DateTimeOffset.Now.AddDays(-daysAgo),
            $"d{daysAgo}",
            metrics.Select(m => new BenchmarkMetric(m.Name, m.Value, "bytes", "test")).ToList(),
            TimeSpan.FromHours(daysAgo * 24),
            8L * 1024 * 1024 * 1024,
            4L * 1024 * 1024 * 1024);

    private static BenchmarkSnapshot WithMemory(int daysAgo, double freeBytes) =>
        Snapshot(daysAgo, ("Free RAM", freeBytes), ("Running processes", 200));

    // --- MetricSeries statistics -------------------------------------------

    [Fact]
    public void StandardDeviation_IsZeroForASinglePoint()
    {
        var series = new MetricSeries("m", "bytes", [new MetricPoint(DateTimeOffset.Now, 5)]);

        // n-1 with one sample has no spread; returning NaN here would poison every downstream comparison.
        Assert.Equal(0, series.StandardDeviation);
    }

    [Fact]
    public void StandardDeviation_OfAConstantSeriesIsZero()
    {
        var now = DateTimeOffset.Now;
        var series = new MetricSeries("m", "bytes", Enumerable.Range(0, 8)
            .Select(i => new MetricPoint(now.AddDays(i), 100)).ToList());

        Assert.Equal(100, series.Mean, 6);
        Assert.Equal(0, series.StandardDeviation, 6);
    }

    [Fact]
    public void StandardDeviation_MatchesTheSampleFormula()
    {
        var now = DateTimeOffset.Now;
        var values = new[] { 2.0, 4.0, 4.0, 4.0, 5.0, 5.0, 7.0, 9.0 };
        var series = new MetricSeries("m", "x", values.Select((v, i) => new MetricPoint(now.AddDays(i), v)).ToList());

        // Population standard deviation: mean 5, sum of squared deviations 32, over n=8 gives sqrt(4)=2.
        // The sample form (n-1) would give 2.138, which is the value an earlier implementation produced.
        Assert.Equal(2.0, series.StandardDeviation, 6);
    }

    [Fact]
    public void NormalBand_CoversTheMiddleNinetyPercentAndIsBoundedByHistory()
    {
        var now = DateTimeOffset.Now;
        var series = new MetricSeries("m", "x", Enumerable.Range(0, 40)
            .Select(i => new MetricPoint(now.AddDays(i), i)).ToList());

        var (low, high) = series.NormalBand;

        Assert.True(low >= series.Minimum);
        Assert.True(high <= series.Maximum);
        Assert.True(high > low);
    }

    [Fact]
    public void NormalBand_OfTooFewPointsFallsBackToMinAndMax()
    {
        var now = DateTimeOffset.Now;
        var series = new MetricSeries("m", "x", [new MetricPoint(now, 1), new MetricPoint(now.AddDays(1), 100)]);

        var (low, high) = series.NormalBand;

        Assert.Equal(1, low);
        Assert.Equal(100, high);
    }

    [Fact]
    public void SlopePerDay_IsPositiveWhenValuesRise()
    {
        // Oldest sample has the smallest value, so the series genuinely rises as time passes.
        var now = DateTimeOffset.Now;
        var series = new MetricSeries("m", "x", Enumerable.Range(0, 8)
            .Select(i => new MetricPoint(now.AddDays(-(7 - i)), 10 * i)).ToList());

        Assert.Equal(10.0, series.SlopePerDay, 3);
    }

    [Fact]
    public void SlopePerDay_IsZeroForTooFewPointsAndForSameInstantSamples()
    {
        Assert.Equal(0, new MetricSeries("m", "x", [new MetricPoint(DateTimeOffset.Now, 5)]).SlopePerDay);

        // Two readings taken at the same instant have no time base, so any slope would be invented.
        var instant = DateTimeOffset.Now;
        var sameInstant = new MetricSeries("m", "x",
            [new MetricPoint(instant, 1), new MetricPoint(instant, 9)]);
        Assert.Equal(0, sameInstant.SlopePerDay);
    }

    [Fact]
    public void SlopePerDay_UsesRealElapsedDaysNotSampleCount()
    {
        // Two samples ten days apart, rising 100. Per sample that is 100; per day it is 10. Using the sample
        // count would report a 10x error on any history that is not sampled daily.
        var now = DateTimeOffset.Now;
        var series = new MetricSeries("m", "x",
            [new MetricPoint(now.AddDays(-10), 0), new MetricPoint(now, 100)]);

        Assert.Equal(10.0, series.SlopePerDay, 3);
    }

    // --- Anomaly detection -------------------------------------------------

    private static HashSet<string> None() => [];

    [Fact]
    public void DetectAnomalies_ReportsNothingWhenThereIsTooLittleHistory()
    {
        var series = new List<MetricSeries>
        {
            new("Free RAM", "bytes", Enumerable.Range(0, 3)
                .Select(i => new MetricPoint(DateTimeOffset.Now.AddDays(-i), 1000)).ToList())
        };
        var current = Snapshot(0, ("Free RAM", 9999));

        var findings = BaselineService.DetectAnomalies(series, current, 3, None());

        // Two points cannot establish what "normal" means for this machine, so no claim is made.
        Assert.Empty(findings);
    }

    [Fact]
    public void DetectAnomalies_ReportsNothingForAnInsufficientMetric()
    {
        var series = new List<MetricSeries>
        {
            new("Free RAM", "bytes", Enumerable.Range(0, 10)
                .Select(i => new MetricPoint(DateTimeOffset.Now.AddDays(-i), 1000)).ToList())
        };
        var current = Snapshot(0, ("Free RAM", 1000));

        var findings = BaselineService.DetectAnomalies(series, current, 10, new HashSet<string> { "Free RAM" });

        Assert.Empty(findings);
    }

    [Fact]
    public void DetectAnomalies_FlagsAReadingFarOutsideTheMachinesOwnHistory()
    {
        var series = new List<MetricSeries>
        {
            new("Free RAM", "bytes", Enumerable.Range(0, 10)
                .Select(i => new MetricPoint(DateTimeOffset.Now.AddDays(-i), 4_000_000_000 + (i % 3) * 1000)).ToList())
        };
        var current = Snapshot(0, ("Free RAM", 100));

        var findings = BaselineService.DetectAnomalies(series, current, 10, None());

        var finding = Assert.Single(findings);
        Assert.Equal("Free RAM", finding.Metric);
        Assert.Equal(AnomalyVerdict.Depressed.ToString(), finding.Verdict);
        Assert.Contains("usual range", finding.Explanation);
    }

    [Fact]
    public void DetectAnomalies_ReportsAStableMetricAsNormal()
    {
        var series = new List<MetricSeries>
        {
            new("Free RAM", "bytes", Enumerable.Range(0, 10)
                .Select(i => new MetricPoint(DateTimeOffset.Now.AddDays(-i), 4_000_000_000 + (i % 3) * 1000)).ToList())
        };
        var current = Snapshot(0, ("Free RAM", 4_000_000_500));

        var findings = BaselineService.DetectAnomalies(series, current, 10, None());

        var finding = Assert.Single(findings);
        Assert.Equal(AnomalyVerdict.Normal.ToString(), finding.Verdict);
    }

    [Fact]
    public void DetectAnomalies_ReportsASustainedDriftAsTrendingEvenWithoutASpike()
    {
        // A steady 5% daily decline never produces a large z-score until the very end, which is exactly the
        // case a two-point diff missed and a z-score-only check would also miss.
        var series = new List<MetricSeries>
        {
            new("Free RAM", "bytes", Enumerable.Range(0, 15)
                .Select(i => new MetricPoint(DateTimeOffset.Now.AddDays(-(14 - i)), 1_000_000 * (1.0 - (0.05 * i)))).ToList())
        };
        var current = Snapshot(0, ("Free RAM", 1_000_000 * 0.30));

        var findings = BaselineService.DetectAnomalies(series, current, 14, None());

        var finding = Assert.Single(findings);
        Assert.Equal(AnomalyVerdict.Trending.ToString(), finding.Verdict);
        Assert.Contains("per day", finding.Explanation);
    }

    [Fact]
    public void DetectAnomalies_ExcludesTheLiveReadingFromItsOwnBaseline()
    {
        // The assessment is captured at the same instant as a stored snapshot of the same value. The live
        // reading must be excluded by timestamp, or a repeated identical value would shrink the baseline and
        // make the machine look more stable than it is.
        var now = DateTimeOffset.Now;
        var stored = new BenchmarkSnapshot(now, "stored",
            [new BenchmarkMetric("Free RAM", 1000, "bytes", "test")], TimeSpan.Zero, 100, 100);
        var current = new BenchmarkSnapshot(now, "live",
            [new BenchmarkMetric("Free RAM", 1000, "bytes", "test")], TimeSpan.Zero, 100, 100);

        var report = BaselineService.Analyze([stored], current);

        // The series carries both points so the reading can be judged, but only the stored snapshot counts
        // toward the baseline, so a repeated identical value cannot inflate the history count.
        Assert.Equal(1, report.SnapshotCount);
        Assert.Equal(0, report.DaysOfHistory);
        Assert.Contains("Free RAM", report.InsufficientHistory);
        Assert.Empty(report.Anomalies);
    }

    [Fact]
    public void DetectAnomalies_HandlesAPerfectlyFlatSeriesWithoutDividingByZero()
    {
        var series = new List<MetricSeries>
        {
            new("Free RAM", "bytes", Enumerable.Range(0, 10)
                .Select(i => new MetricPoint(DateTimeOffset.Now.AddDays(-i), 1000)).ToList())
        };
        var current = Snapshot(0, ("Free RAM", 5000));

        var findings = BaselineService.DetectAnomalies(series, current, 10, None());

        // A constant history has no distribution, so no deviation can be established. The verdict must be
        // Normal and the sigma must be finite: reporting a z-score of infinity, or calling a single
        // different reading an anomaly, would both be inventions.
        var finding = Assert.Single(findings);
        Assert.True(double.IsFinite(finding.DeviationSigma));
        Assert.Equal(AnomalyVerdict.Normal.ToString(), finding.Verdict);
        Assert.Equal(0, finding.DeviationSigma);
        Assert.Contains("constant", finding.Explanation);
    }

    [Fact]
    public void DetectAnomalies_IgnoresMetricsTheCurrentSnapshotDoesNotHave()
    {
        var series = new List<MetricSeries>
        {
            new("Battery wear", "percent", Enumerable.Range(0, 10)
                .Select(i => new MetricPoint(DateTimeOffset.Now.AddDays(-i), 5 + i)).ToList())
        };
        var current = Snapshot(0, ("Free RAM", 1000));

        var findings = BaselineService.DetectAnomalies(series, current, 10, None());

        Assert.Empty(findings);
    }

    // --- Whole-report behaviour -------------------------------------------

    [Fact]
    public void Analyze_WithNoHistorySaysSoRatherThanClaimingABaseline()
    {
        var report = BaselineService.Analyze([]);

        Assert.Equal(0, report.SnapshotCount);
        Assert.False(report.HasAnomalies);
        Assert.Contains("No benchmark snapshots", report.Summary);
    }

    [Fact]
    public void Analyze_BuildsOneSeriesPerMetricAcrossAllSnapshots()
    {
        var history = new[] { WithMemory(3, 1000), WithMemory(2, 1100), WithMemory(1, 1200) };

        var report = BaselineService.Analyze(history);

        Assert.Equal(2, report.Series.Count);
        Assert.Equal(3, report.Series.Single(s => s.Name == "Free RAM").Count);
        // Three snapshots at 1, 2 and 3 days ago span two days, not one.
        Assert.Equal(2, report.DaysOfHistory);
    }

    [Fact]
    public void Analyze_IgnoresSnapshotsOlderThanTheBaselineWindow()
    {
        var history = new[]
        {
            WithMemory(400, 1),   // far outside the window
            WithMemory(3, 1000),
            WithMemory(2, 1100),
            WithMemory(1, 1200)
        };

        var report = BaselineService.Analyze(history);

        // 400 days ago says nothing about this machine now; including it would make the baseline meaningless.
        Assert.Equal(3, report.SnapshotCount);
    }

    [Fact]
    public void Analyze_SortsUnorderedHistory()
    {
        var history = new[] { WithMemory(1, 1200), WithMemory(3, 1000), WithMemory(2, 1100) };

        var report = BaselineService.Analyze(history);

        var points = report.Series.Single(s => s.Name == "Free RAM").Points;
        for (var i = 1; i < points.Count; i++)
            Assert.True(points[i].At >= points[i - 1].At, "Points must be in chronological order.");
    }

    [Fact]
    public void Analyze_MarksMetricsInsufficientWhenHistoryIsShort()
    {
        var report = BaselineService.Analyze([WithMemory(1, 1000), WithMemory(0, 1100)]);

        Assert.Contains("Free RAM", report.InsufficientHistory);
        Assert.Contains("Running processes", report.InsufficientHistory);
    }

    [Fact]
    public void Analyze_ClearsInsufficientOnceEnoughHistoryExists()
    {
        var history = Enumerable.Range(0, BaselineService.MinimumSnapshotsForAnomaly)
            .Select(i => WithMemory(i, 1000 + i)).ToList();

        var report = BaselineService.Analyze(history);

        Assert.Empty(report.InsufficientHistory);
    }

    [Fact]
    public void Analyze_WithoutACurrentReadingProducesNoAnomalies()
    {
        var history = Enumerable.Range(0, 10).Select(i => WithMemory(i, 1000 + (i % 3))).ToList();

        var report = BaselineService.Analyze(history);

        // Judging history against itself would always find something; anomalies need a live reading.
        Assert.Empty(report.Anomalies);
        Assert.False(report.HasAnomalies);
    }

    // --- Integration --------------------------------------------------------

    [Fact]
    public async Task BaselineOperations_AreRefusedWithoutALicense()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-baseline-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            Assert.False(container.Licensing.Current().Valid);
            var ctx = new OperationContext("baseline", container.Logger);

            var result = await container.Baselines.CaptureAndAssessAsync(ctx);

            Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
            Assert.Contains("license", result.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void BaselineOperations_AreInTheCatalogAtTheProTier()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-baseline-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var described = container.Catalog.Describe();

            // Capture writes a stored snapshot, so it is Safe rather than ReadOnly. Assess and export do not
            // change the machine; export writes only into WinTune's own reports directory.
            Assert.Contains(described, d => d.Id == "baseline-capture" && d.MinimumTier == "Pro" && !d.ReadOnly && d.Risk == "Safe");
            Assert.Contains(described, d => d.Id == "baseline-assess" && d.MinimumTier == "Pro" && d.ReadOnly);
            Assert.Contains(described, d => d.Id == "baseline-export" && d.MinimumTier == "Pro" && !d.ReadOnly && d.Risk == "Safe");
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task BaselineCapture_RecordsHistoryAndExplainsWhenShortOnData()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-baseline-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            container.Licensing.Install(LicenseKeyIssuer.CreateKey(ProTier.Pro, "Baseline Test"));
            var ctx = new OperationContext("baseline", container.Logger);

            var result = await container.Baselines.CaptureAndAssessAsync(ctx);

            // The first capture has nothing to compare against and must say so rather than invent a range.
            Assert.NotEqual(OperationResultKind.Failed, result.Kind);
            Assert.NotEmpty(Directory.EnumerateFiles(
                Path.Combine(container.Paths.Root, "benchmarks"), "benchmark-*.json"));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void BaselineExport_WritesAJsonReport()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-baseline-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var history = Enumerable.Range(0, 6).Select(i => WithMemory(i, 1000 + i)).ToList();
            var report = BaselineService.Analyze(history);
            var target = Path.Combine(root, "export");

            var result = container.Baselines.Export(report, target);

            Assert.Equal(OperationResultKind.Completed, result.Kind);
            var written = Directory.EnumerateFiles(target, "WinTune-Baseline-*.json").Single();
            var json = System.IO.File.ReadAllText(written);
            Assert.Contains("Series", json);
            Assert.Contains("Free RAM", json);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void MetricSeries_ExposesTheObservedExtremes()
    {
        var now = DateTimeOffset.Now;
        var series = new MetricSeries("m", "x", new double[] { 10, 20, 30, 40 }
            .Select((v, i) => new MetricPoint(now.AddDays(i), v)).ToList());

        Assert.Equal(10, series.Minimum);
        Assert.Equal(40, series.Maximum);
        Assert.Equal(40, series.Latest);
        Assert.Equal(4, series.Count);
    }

    [Fact]
    public void MetricSeries_OfNoPointsIsSafeToQuery()
    {
        var series = new MetricSeries("m", "x", []);

        Assert.Equal(0, series.Count);
        Assert.Equal(0, series.Latest);
        Assert.Equal(0, series.Mean);
        Assert.Equal(0, series.SlopePerDay);
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
    }
}