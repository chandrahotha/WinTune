using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// Trend direction, recurring-fault detection and storage growth.
/// </summary>
/// <remarks>
/// Two design decisions are load-bearing here and easy to undo by accident. Fault signatures must normalise the
/// parts that change every occurrence, or nothing is ever detected as recurring. And no output may be a
/// forecast — a run rate and a direction, never a date.
/// </remarks>
public sealed class AnalyticsTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-analytics-{Guid.NewGuid():N}");

    private static BenchmarkMetric Metric(string name, double value, string unit = "%") =>
        new(name, value, unit, "test");

    private static BenchmarkSnapshot Snapshot(int day, params BenchmarkMetric[] metrics) =>
        new(new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero).AddDays(day), $"day-{day}", metrics,
            TimeSpan.FromSeconds(30), 8L * 1024 * 1024 * 1024, 4L * 1024 * 1024 * 1024);

    private static OperationHistoryEntry Entry(string name, int day, OperationResultKind kind = OperationResultKind.Failed) =>
        new($"OP-{day}", name, kind, new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero).AddDays(day),
            new DateTimeOffset(2026, 9, 1, 0, 5, 0, TimeSpan.Zero).AddDays(day), false, "summary");

    // --- Signature stability ----------------------------------------------

    [Fact]
    public void TheSameFaultWithADifferentPathKeepsTheSameSignature()
    {
        // This is the property that makes recurring detection work at all. Event text routinely embeds a
        // timestamp, a path or a device address; without normalisation every occurrence looks unique and the
        // report is permanently empty on a machine with a genuinely repeating fault.
        var a = AnalyticsService.Signature(@"Failed: C:\Users\alice\AppData\Local\Temp\x.dll");
        var b = AnalyticsService.Signature(@"Failed: C:\Users\bob\AppData\Local\Temp\y.dll");

        Assert.Equal(a, b);
    }

    [Fact]
    public void TheSameFaultWithDifferentEventIdsKeepsTheSameSignature()
    {
        Assert.Equal(
            AnalyticsService.Signature("Disk fault 0x1A on device 3"),
            AnalyticsService.Signature("Disk fault 0x9F on device 7"));
    }

    [Fact]
    public void TheSameFaultWithDifferentQuotedTextKeepsTheSameSignature()
    {
        Assert.Equal(
            AnalyticsService.Signature(@"Service ""Spooler"" did not respond"),
            AnalyticsService.Signature(@"Service ""BITS"" did not respond"));
    }

    [Fact]
    public void DifferentFaultsKeepDifferentSignatures()
    {
        var disk = AnalyticsService.Signature("Disk fault on device 3");
        var service = AnalyticsService.Signature("Service did not respond");

        Assert.NotEqual(disk, service);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyTitleHasNoSignatureRatherThanABlankOne(string? title)
    {
        Assert.Equal(string.Empty, AnalyticsService.Signature(title));
    }

    // --- Recurring detection ----------------------------------------------

    [Fact]
    public void ARepeatingFaultIsDetected()
    {
        var history = new List<OperationHistoryEntry>
        {
            Entry("Disk fault", 1), Entry("Disk fault", 3), Entry("Disk fault", 7),
            Entry("Service down", 2)
        };

        var faults = AnalyticsService.DetectRecurringFaults(history);

        // Only the one that repeated is reported. A single occurrence of anything is not a pattern.
        Assert.Single(faults);
        Assert.Equal(3, faults[0].Occurrences);
        // Day 1 to day 7.
        Assert.Equal(6, faults[0].Span.TotalDays);
    }

    [Fact]
    public void ASuccessfulOperationRepeatingIsNotAFault()
    {
        var history = new List<OperationHistoryEntry>
        {
            Entry("Safe cache cleanup", 1, OperationResultKind.Completed),
            Entry("Safe cache cleanup", 2, OperationResultKind.Completed),
            Entry("Safe cache cleanup", 3, OperationResultKind.Completed)
        };

        // A regular schedule completing on time is a pattern worth noticing, not a fault.
        Assert.Empty(AnalyticsService.DetectRecurringFaults(history));
    }

    [Fact]
    public void APartialFailureCountsAsAFault()
    {
        var history = new List<OperationHistoryEntry>
        {
            Entry("Printer repair", 1, OperationResultKind.PartialSuccess),
            Entry("Printer repair", 2, OperationResultKind.PartialSuccess)
        };

        Assert.Single(AnalyticsService.DetectRecurringFaults(history));
    }

    [Fact]
    public void FaultsWithVaryingDetailsStillGroupTogether()
    {
        var history = new List<OperationHistoryEntry>
        {
            Entry("Failed: C:\\a\\1.dll", 1), Entry("Failed: C:\\b\\2.dll", 2), Entry("Failed: C:\\c\\3.dll", 3)
        };

        Assert.Single(AnalyticsService.DetectRecurringFaults(history));
    }

    [Fact]
    public void NoHistoryIsNotAFaultReport()
    {
        Assert.Empty(AnalyticsService.DetectRecurringFaults([]));
    }

    [Fact]
    public void ARecurringFaultIsNeverCalledAnIntrusion()
    {
        var history = new List<OperationHistoryEntry> { Entry("Logon failure", 1), Entry("Logon failure", 2) };

        var fault = AnalyticsService.DetectRecurringFaults(history).Single();

        Assert.DoesNotContain("intrusion", fault.Meaning, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("attack", fault.Meaning, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("compromised", fault.Meaning, StringComparison.OrdinalIgnoreCase);
    }

    // --- Trends ------------------------------------------------------------

    [Fact]
    public void ARisingMetricIsReportedAsRising()
    {
        var snapshots = new List<BenchmarkSnapshot>
        {
            Snapshot(0, Metric("CPU used", 10)), Snapshot(1, Metric("CPU used", 20)), Snapshot(2, Metric("CPU used", 30))
        };

        var trend = AnalyticsService.BuildTrends(snapshots).Single(t => t.Metric == "CPU used");

        Assert.Equal(TrendDirection.Rising, trend.Direction);
        Assert.Equal(10, trend.SlopePerDay, 3);
        Assert.True(trend.IsConcerning);
    }

    [Fact]
    public void ARisingMetricThatIsFineWhenItRisesIsNotAConcern()
    {
        // Available memory rising is good news. Inferring "lower is better" from a unit name would report this
        // backwards, so the direction that is "bad" is declared per metric instead.
        var snapshots = new List<BenchmarkSnapshot>
        {
            Snapshot(0, Metric("Memory free", 10)), Snapshot(1, Metric("Memory free", 20)), Snapshot(2, Metric("Memory free", 30))
        };

        var trend = AnalyticsService.BuildTrends(snapshots).Single();

        Assert.Equal(TrendDirection.Rising, trend.Direction);
        Assert.False(trend.IsConcerning);
    }

    [Fact]
    public void AFlatMetricIsReportedAsFlat()
    {
        var snapshots = new List<BenchmarkSnapshot>
        {
            Snapshot(0, Metric("CPU used", 20)), Snapshot(1, Metric("CPU used", 20)), Snapshot(2, Metric("CPU used", 21))
        };

        var trend = AnalyticsService.BuildTrends(snapshots).Single();

        Assert.Equal(TrendDirection.Flat, trend.Direction);
        Assert.False(trend.IsConcerning);
    }

    [Fact]
    public void TooFewSamplesProduceNoDirectionRatherThanAGuess()
    {
        var snapshots = new List<BenchmarkSnapshot> { Snapshot(0, Metric("CPU used", 10)), Snapshot(1, Metric("CPU used", 90)) };

        var trend = AnalyticsService.BuildTrends(snapshots).Single();

        // Two samples 80 points apart would produce a confident and meaningless direction.
        Assert.Equal(TrendDirection.Unknown, trend.Direction);
        Assert.Contains("too few", trend.Statement, StringComparison.OrdinalIgnoreCase);
        Assert.False(trend.IsConcerning);
    }

    [Fact]
    public void AnOutlierDoesNotDominateTheDirection()
    {
        // This is why the estimator is a median of pairwise slopes rather than a fitted line. For this series a
        // least-squares fit reported 7.9 per day - worse than comparing first to last - because the outlier sits
        // furthest from the fitted line. The median reports 0.875, an order of magnitude smaller.
        var clean = new List<BenchmarkSnapshot>
        {
            Snapshot(0, Metric("CPU used", 20)), Snapshot(1, Metric("CPU used", 22)),
            Snapshot(2, Metric("CPU used", 21)), Snapshot(4, Metric("CPU used", 23))
        };
        var withOutlier = new List<BenchmarkSnapshot>
        {
            Snapshot(0, Metric("CPU used", 20)), Snapshot(1, Metric("CPU used", 22)),
            Snapshot(2, Metric("CPU used", 21)), Snapshot(3, Metric("CPU used", 95)), Snapshot(4, Metric("CPU used", 23))
        };

        var cleanSlope = AnalyticsService.BuildTrends(clean).Single().SlopePerDay;
        var pollutedSlope = AnalyticsService.BuildTrends(withOutlier).Single().SlopePerDay;

        // A median of pairwise slopes tolerates up to half the samples being wrong, so one bad point among five
        // may shift it slightly but cannot let it dominate.
        Assert.True(Math.Abs(pollutedSlope - cleanSlope) < 2,
            $"One outlier among five moved the slope from {cleanSlope:F2} to {pollutedSlope:F2}, which is more than the estimator should tolerate.");

        // And it is nowhere near the magnitude of the outlier itself.
        Assert.True(Math.Abs(pollutedSlope) < 5, $"An outlier of +74 points produced a slope of {pollutedSlope:F2}, which means the fit is still tracking it.");
    }

    [Fact]
    public void AConsistentRiseIsStillDetectedDespiteTheRobustEstimator()
    {
        // Robustness must not flatten a real trend.
        var snapshots = new List<BenchmarkSnapshot>
        {
            Snapshot(0, Metric("CPU used", 10)), Snapshot(1, Metric("CPU used", 25)),
            Snapshot(2, Metric("CPU used", 40)), Snapshot(3, Metric("CPU used", 55))
        };

        var trend = AnalyticsService.BuildTrends(snapshots).Single();

        Assert.Equal(TrendDirection.Rising, trend.Direction);
        Assert.True(trend.SlopePerDay > 10);
    }

    [Fact]
    public void SamplesSharingOneInstantDoNotDivideByZero()
    {
        var at = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
        var slope = AnalyticsService.SlopePerDay([at, at, at], [1, 2, 3]);

        Assert.Equal(0, slope);
    }

    [Fact]
    public void ASingleSampleHasNoSlope()
    {
        Assert.Equal(0, AnalyticsService.SlopePerDay([DateTimeOffset.Now], [5]));
    }

    [Fact]
    public void NoSnapshotsProduceNoTrends()
    {
        Assert.Empty(AnalyticsService.BuildTrends([]));
    }

    // --- Storage growth ----------------------------------------------------

    [Fact]
    public void ShrinkingFreeSpaceIsReportedAsShrinking()
    {
        var snapshots = new List<BenchmarkSnapshot>
        {
            Snapshot(0, Metric("C: free", 100_000_000_000)), Snapshot(1, Metric("C: free", 90_000_000_000)),
            Snapshot(2, Metric("C: free", 80_000_000_000))
        };

        var growth = AnalyticsService.BuildStorageGrowth(snapshots).Single();

        Assert.True(growth.IsShrinking);
        Assert.Equal(-20_000_000_000, growth.ChangeBytes);
        Assert.Contains("run rate", growth.Statement, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GrowingFreeSpaceIsNotReportedAsShrinking()
    {
        var snapshots = new List<BenchmarkSnapshot>
        {
            Snapshot(0, Metric("C: free", 80_000_000_000)), Snapshot(1, Metric("C: free", 90_000_000_000)),
            Snapshot(2, Metric("C: free", 100_000_000_000))
        };

        Assert.False(AnalyticsService.BuildStorageGrowth(snapshots).Single().IsShrinking);
    }

    [Fact]
    public void StorageGrowthNeverPredictsTheDayADriveWillFill()
    {
        var snapshots = new List<BenchmarkSnapshot>
        {
            Snapshot(0, Metric("C: free", 100_000_000_000)), Snapshot(1, Metric("C: free", 90_000_000_000)),
            Snapshot(2, Metric("C: free", 80_000_000_000))
        };

        var growth = AnalyticsService.BuildStorageGrowth(snapshots).Single();

        // A run rate is a measurement. Extrapolating it to a date produces a confident answer that is wrong the
        // moment the user deletes something large, so the date is not offered.
        Assert.DoesNotContain("will be full", growth.Statement, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("days until", growth.Statement, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TooFewSnapshotsProduceNoStorageGrowth()
    {
        Assert.Empty(AnalyticsService.BuildStorageGrowth([Snapshot(0, Metric("C: free", 100))]));
        Assert.Empty(AnalyticsService.BuildStorageGrowth([]));
    }

    // --- Report ------------------------------------------------------------

    [Fact]
    public void AnEmptyReportSaysWhatIsMissingRatherThanClaimingNoProblems()
    {
        var report = new AnalyticsReport([], [], [], 0, 0, ["no benchmark snapshots have been captured"]);

        Assert.Contains("No trend data", report.Summary, StringComparison.Ordinal);
        Assert.Contains("no benchmark snapshots", report.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.False(report.HasConcerns);
    }

    [Fact]
    public void SamplesSecondsApartProduceNoRateAndSayWhy()
    {
        // Four snapshots taken during one diagnostic run are seconds apart. Dividing by that span and scaling to a
        // day produced figures in the gigabytes per day, and a "Free RAM: rising" line while free memory fell.
        var snapshots = new List<BenchmarkSnapshot>();
        for (var i = 0; i < 4; i++)
            snapshots.Add(new BenchmarkSnapshot(
                new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero).AddSeconds(i * 20),
                $"run-{i}", [Metric("Free RAM", 1_800_000_000, "bytes")],
                TimeSpan.FromSeconds(30), 8, 4));

        var trend = AnalyticsService.BuildTrends(snapshots).Single();

        Assert.Equal(TrendDirection.Unknown, trend.Direction);
        Assert.Equal(0, trend.SlopePerDay);
        Assert.Contains("too short", trend.Statement, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AByteRateIsShownScaledRatherThanAsRawDigits()
    {
        var snapshots = new List<BenchmarkSnapshot>
        {
            Snapshot(0, Metric("Free RAM", 1_800_000_000, "bytes")), Snapshot(2, Metric("Free RAM", 1_600_000_000, "bytes")),
            Snapshot(4, Metric("Free RAM", 1_400_000_000, "bytes"))
        };

        var trend = AnalyticsService.BuildTrends(snapshots).Single();

        Assert.Equal(TrendDirection.Falling, trend.Direction);
        // The rate and the endpoints are all scaled. "100000000 bytes per day" and "1800000000.0 bytes" are the
        // unreadable forms this replaced.
        Assert.DoesNotContain("bytes per day", trend.Statement, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("1800000000", trend.Statement, StringComparison.Ordinal);
        Assert.Contains("MB per day", trend.Statement, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1.7 GB", trend.Statement, StringComparison.Ordinal);
    }

    [Fact]
    public void FallingFreeMemoryIsAConcernWhileFallingFreeDiskIsToo()
    {
        // The headroom figures are the ones users run out of, so a fall in them matters. Reporting only the
        // rising direction as bad flagged high memory use and ignored free memory dropping.
        Assert.True(MetricTrend.BadWhenFalling("Free RAM"));
        Assert.True(MetricTrend.BadWhenFalling("C: free"));
        Assert.False(MetricTrend.BadWhenFalling("Memory in use"));
    }

    [Fact]
    public void RisingFreeMemoryIsNotAConcern()
    {
        // The mirror image: more free memory is good news, so it must not be reported as a problem.
        Assert.False(MetricTrend.BadWhenRising("Free RAM"));
        Assert.False(MetricTrend.BadWhenRising("C: free"));
    }

    [Fact]
    public void ATrendStatementNeverContainsAFormatSpecifierByMistake()
    {
        // A stray ')' inside a format specifier makes .NET emit the specifier text itself, which is how the
        // statement came to read "F2) bytes per day".
        var snapshots = new List<BenchmarkSnapshot>
        {
            Snapshot(0, Metric("CPU used", 10)), Snapshot(1, Metric("CPU used", 20)), Snapshot(2, Metric("CPU used", 30))
        };

        var statement = AnalyticsService.BuildTrends(snapshots).Single().Statement;

        Assert.DoesNotContain("F2", statement, StringComparison.Ordinal);
        Assert.DoesNotContain("{:", statement, StringComparison.Ordinal);
    }

    [Fact]
    public void TheAnalyticsOperationIsReadOnlyAndProOnly()
    {
        var root = NewRoot();
        try
        {
            var contract = ServiceContainer.Create(root).Catalog.ContractFor("analytics-trends");

            Assert.NotNull(contract);
            Assert.Equal(OperationRisk.ReadOnly, contract!.Risk);
            Assert.Equal(ProTier.Pro, contract.MinimumTier);
            Assert.False(contract.RequiresElevation);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch { }
    }
}
