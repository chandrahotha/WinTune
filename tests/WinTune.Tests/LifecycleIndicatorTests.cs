using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// Hardware lifecycle indicators.
/// </summary>
/// <remarks>
/// Most of these assertions are about what the service must never say. Vendors sell remaining-lifespan figures on
/// batteries and disks; the numbers are usually extrapolations from coarse counters, and they are wrong often
/// enough to mislead whoever acts on them.
/// </remarks>
public sealed class LifecycleIndicatorTests
{
    // --- The prohibition ----------------------------------------------------

    [Fact]
    public void NoIndicatorPhrasingClaimsRemainingLifespanOrPredictsFailure()
    {
        string[] forbidden =
        [
            "will last", "remaining life", "years left", "months left", "estimated failure",
            "expected lifespan", "time to failure", "end of life", "good for another", "life expectancy"
        ];

        var indicators = new[]
        {
            LifecycleIndicatorService.BatteryWear(4400, 5000, 10),
            LifecycleIndicatorService.BatteryWear(3000, 5000, 10),
            LifecycleIndicatorService.DiskCondition("SSD", 0, 0, out _),
            LifecycleIndicatorService.DiskCondition("HDD", 400, 12, out _),
            LifecycleIndicatorService.StartupTrend([10, 11, 10, 12, 11]),
            LifecycleIndicatorService.StartupTrend([10, 11, 10, 40, 45])
        };

        foreach (var indicator in indicators)
        {
            var text = $"{indicator.State} {indicator.Basis} {indicator.Detail} {indicator.StatedClaim}";
            foreach (var phrase in forbidden)
            {
                Assert.DoesNotContain(phrase, text, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void AHealthyIndicatorDoesNotSayThePartWillBeFine()
    {
        var healthy = LifecycleIndicatorService.BatteryWear(4900, 5000, 10);

        Assert.Equal("No elevated risk indicated by the evidence above.", healthy.StatedClaim);
        Assert.False(healthy.ElevatedRisk);
        Assert.Contains("says nothing about when the battery will fail", healthy.Detail);
    }

    [Fact]
    public void EveryIndicatorStatesItsBasisAndSampleCount()
    {
        // A percentage with no stated basis invites the reader to supply their own conclusion.
        var indicators = new[]
        {
            LifecycleIndicatorService.BatteryWear(4400, 5000, 7),
            LifecycleIndicatorService.DiskCondition("HDD", 12, 3, out _),
            LifecycleIndicatorService.StartupTrend([8, 9, 8, 9, 8])
        };

        Assert.All(indicators, i =>
        {
            Assert.False(string.IsNullOrWhiteSpace(i.Basis));
            Assert.True(i.SampleCount > 0);
            Assert.Contains("sample", i.Basis, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void EveryIndicatorStatesTheStrongestClaimItIsAllowedToMake()
    {
        var worn = LifecycleIndicatorService.BatteryWear(3000, 5000, 10);
        var healthy = LifecycleIndicatorService.BatteryWear(4900, 5000, 10);

        Assert.Equal("Elevated risk, based on the evidence above.", worn.StatedClaim);
        Assert.Equal("No elevated risk indicated by the evidence above.", healthy.StatedClaim);
    }

    // --- Sample sufficiency -------------------------------------------------

    [Fact]
    public void AnIndicatorWithTooFewSamplesIsNotReportedRatherThanReportedAsReassuring()
    {
        // A single battery reading produces no trend, and presenting one as a healthy indicator would be
        // inventing a measurement.
        var sparse = LifecycleIndicatorService.BatteryWear(4000, 5000, 1);

        Assert.False(sparse.IsReportable);
        Assert.Equal("Not enough evidence", sparse.State);
        Assert.False(sparse.ElevatedRisk);
    }

    [Fact]
    public void TooFewSamplesNeverRaisesElevatedRisk()
    {
        // Absence of evidence must not read as risk, any more than as health.
        var sparse = LifecycleIndicatorService.StartupTrend([9, 40]);

        Assert.False(sparse.IsReportable);
        Assert.False(sparse.ElevatedRisk);
    }

    [Fact]
    public void TwoSamplesAreStillNotEnoughForATrend()
    {
        Assert.False(LifecycleIndicatorService.StartupTrend([9, 40]).IsReportable);
    }

    [Fact]
    public void ThreeSamplesAreTheMinimum()
    {
        Assert.True(LifecycleIndicatorService.StartupTrend([9, 10, 11]).IsReportable);
    }

    // --- Battery ------------------------------------------------------------

    [Fact]
    public void BatteryWearBandsAreDescribedAsWearNotAsCondition()
    {
        Assert.Equal("Little wear evident", LifecycleIndicatorService.BatteryWear(4900, 5000, 5).State);
        Assert.Equal("Some wear", LifecycleIndicatorService.BatteryWear(4400, 5000, 5).State);
        Assert.Equal("Worn", LifecycleIndicatorService.BatteryWear(3800, 5000, 5).State);
        Assert.Equal("Substantially worn", LifecycleIndicatorService.BatteryWear(2800, 5000, 5).State);
    }

    [Fact]
    public void ABatteryReportingMoreThanDesignCapacityIsCalledAReadingFault()
    {
        // A full charge above design capacity is a reporting artefact, not superbattery technology.
        var indicator = LifecycleIndicatorService.BatteryWear(5500, 5000, 5);

        Assert.Equal("Not reported", indicator.State);
        Assert.False(indicator.ElevatedRisk);
        Assert.Contains("reading is wrong", indicator.Detail);
        Assert.Contains("Recalibrating", indicator.Detail);
    }

    [Fact]
    public void NonPositiveCapacitiesDoNotProduceAReading()
    {
        Assert.False(LifecycleIndicatorService.BatteryWear(0, 5000, 5).IsReportable);
        Assert.False(LifecycleIndicatorService.BatteryWear(4000, 0, 5).IsReportable);
    }

    [Fact]
    public void WearCrossingTwentyPercentIsElevatedAndSaysItIsNotALifespanFigure()
    {
        var indicator = LifecycleIndicatorService.BatteryWear(3900, 5000, 5);

        Assert.True(indicator.ElevatedRisk);
        Assert.Contains("no lifespan figure follows from it", indicator.Detail);
    }

    // --- Disk ---------------------------------------------------------------

    [Fact]
    public void ADiskWithNoUnusableSectorsIsNotReportedAsElevated()
    {
        var indicator = LifecycleIndicatorService.DiskCondition("SSD", 0, 0, out var elevated);

        Assert.False(elevated);
        Assert.Contains("current state, not a guarantee", indicator.Detail);
    }

    [Fact]
    public void AnyUnusableSectorIsElevatedAndRecommendsABackup()
    {
        var indicator = LifecycleIndicatorService.DiskCondition("HDD", 1, 0, out var elevated);

        Assert.True(elevated);
        Assert.Contains("back up", indicator.Detail);
        Assert.Contains("not a prediction of failure", indicator.Detail);
    }

    [Fact]
    public void RepeatedSectorErrorsAreDistinguishedFromAFew()
    {
        Assert.Contains("small number", LifecycleIndicatorService.DiskCondition("HDD", 3, 1, out _).State);
        Assert.Contains("Repeated", LifecycleIndicatorService.DiskCondition("HDD", 200, 40, out _).State);
    }

    [Fact]
    public void ADriveThatPublishesNoCountersIsNotReportedAsClean()
    {
        // Verified on real hardware: an NVMe SSD here exposes no reliability counters at all. Casting the missing
        // values to zero would have produced "no unusable sectors have been reported" on the strength of a
        // counter nobody provided - the same fail-open shape as the restore-point bug, in a new place.
        var indicator = LifecycleIndicatorService.DiskCondition("SSD", 0, 0, countersAvailable: false, out var elevated);

        Assert.False(indicator.IsReportable);
        Assert.False(elevated);
        Assert.Equal("Not reported", indicator.State);
        Assert.Contains("not the same as the drive reporting a clean bill of health", indicator.Detail);
    }

    [Fact]
    public void ADriveThatReportsZeroCountersIsDifferentFromOneThatReportsNone()
    {
        var clean = LifecycleIndicatorService.DiskCondition("HDD", 0, 0, countersAvailable: true, out var elevated);

        Assert.True(clean.IsReportable);
        Assert.False(elevated);
        Assert.Equal("No reallocated or pending sectors reported", clean.State);
    }

    [Fact]
    public void TheDiskBasisSaysTheCountersAreCumulativeRatherThanASampleSeries()
    {
        var indicator = LifecycleIndicatorService.DiskCondition("HDD", 5, 2, out _);

        Assert.Contains("cumulative", indicator.Basis);
        Assert.Equal(7, indicator.SampleCount);
    }

    // --- Startup ------------------------------------------------------------

    [Fact]
    public void ASlowdownIsReportedAsDirectionAndMagnitudeRatherThanAsADate()
    {
        var indicator = LifecycleIndicatorService.StartupTrend([10, 10, 10, 45, 48, 50]);

        Assert.True(indicator.ElevatedRisk);
        Assert.Contains("Slower than earlier samples", indicator.State);
        Assert.Contains("not a statement about this machine's serviceable life", indicator.Detail);
    }

    [Fact]
    public void ASpeedupIsNotReportedAsAnImprovementClaim()
    {
        var indicator = LifecycleIndicatorService.StartupTrend([50, 48, 45, 10, 10, 10]);

        Assert.Contains("Faster than earlier samples", indicator.State);
        Assert.False(indicator.ElevatedRisk);
    }

    [Fact]
    public void StableStartupIsDescribedAsStableRatherThanAsGood()
    {
        var indicator = LifecycleIndicatorService.StartupTrend([12, 11, 12, 11, 12]);

        Assert.Equal("Broadly stable", indicator.State);
        Assert.False(indicator.ElevatedRisk);
    }

    [Fact]
    public void TheStartupBasisNamesTheWindowItCompared()
    {
        var indicator = LifecycleIndicatorService.StartupTrend([10, 11, 10, 12, 11]);

        Assert.Contains("earliest 3", indicator.Basis);
        Assert.Contains("most recent 3", indicator.Basis);
        Assert.Contains("across 5 sample(s)", indicator.Basis);
    }

    [Fact]
    public void AnEmptyStartupSeriesIsNotAHealthyResult()
    {
        var indicator = LifecycleIndicatorService.StartupTrend([]);

        Assert.False(indicator.IsReportable);
        Assert.Equal("Not enough evidence", indicator.State);
    }

    // --- The service surface ------------------------------------------------

    [Fact]
    public void TheServiceExposesNoMethodThatPredictsOrEstimatesLifespan()
    {
        // A guard against a future method named PredictFailure or EstimateLifespan being added here.
        var methods = typeof(LifecycleIndicatorService)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(m => m.Name).ToList();

        Assert.DoesNotContain(methods, n => n.Contains("Predict", StringComparison.OrdinalIgnoreCase)
                                          || n.Contains("Forecast", StringComparison.OrdinalIgnoreCase)
                                          || n.Contains("Lifespan", StringComparison.OrdinalIgnoreCase)
                                          || n.Contains("Longevity", StringComparison.OrdinalIgnoreCase)
                                          || n.Contains("TimeLeft", StringComparison.OrdinalIgnoreCase));
    }
}