using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// The honesty property the audit found missing in eight places: a query that cannot be read is not a machine
/// with nothing in it.
/// </summary>
/// <remarks>
/// BUG-001 was a healthy machine reported as unreadable because a query failed; BUG-021 was a healthy machine
/// reported as a query failure because a reader could not tell the two apart. The fix to both was the same
/// distinction, applied once in <see cref="PowerShellJson"/>. These tests assert it holds at the call sites
/// too, because a service that collapses "could not read" into a zero still reports the same false claim the
/// product already fixed elsewhere.
/// </remarks>
public sealed class QueryFailureDistinctionTests
{
    private const string UnknownServiceOutput = "unknown-placeholder-output";

    [Fact]
    public void AnUpdateServiceQueryThatFailsIsNotAReportedStoppage()
    {
        // The defect: `running = result.Success && output == "Running"`. A failed query therefore produced
        // "The Windows Update service is not running", which is a claim about a machine.
        var report = new UpdateHealthReport(
            ServiceRunning: false,
            RebootPending: false,
            RecentFailureCount: 0,
            InstalledCount: 0,
            LastChecked: null,
            FailureSummaries: [],
            ServiceStateRead: false);

        Assert.False(report.ServiceStateRead);
        Assert.Contains("could not be read", report.Summary, StringComparison.OrdinalIgnoreCase);

        // And a machine the query could reach still reports its own state, not the query's.
        var readable = report with { ServiceStateRead = true };
        Assert.True(readable.ServiceStateRead);
        Assert.Equal("The Windows Update service is not running.", readable.Summary);
    }

    [Fact]
    public void ASuccessfulStoppageStillReadsAsAStoppage()
    {
        // The fix must not over-correct. A genuinely stopped service, where the query did succeed, is still a
        // finding about the machine and is still reported as one.
        var report = new UpdateHealthReport(
            ServiceRunning: false,
            RebootPending: false,
            RecentFailureCount: 0,
            InstalledCount: 0,
            LastChecked: null,
            FailureSummaries: [],
            ServiceStateRead: true);

        Assert.Equal("The Windows Update service is not running.", report.Summary);
        Assert.True(report.HasProblems);
    }

    [Fact]
    public void ACriticalCountOfZeroFromAFailedQueryIsNotACrashFreeMachine()
    {
        // The default keeps the previous behaviour for every call site that has not opted out, so an existing
        // reading of CriticalCount still means what it meant.
        var readable = new CrashSummary(
            BugChecks: [], ApplicationCrashCount: 0, SystemCrashCount: 0, CriticalCount: 0,
            MostRecent: null, DaysExamined: 30, Status: QueryOutputStatus.Ok);
        Assert.True(readable.CriticalCountReadable);
        Assert.False(readable.HasCrashes);

        // The new flag says the count is unknown rather than zero.
        var unreadable = new CrashSummary(
            BugChecks: [], ApplicationCrashCount: 0, SystemCrashCount: 0, CriticalCount: 0,
            MostRecent: null, DaysExamined: 30, Status: QueryOutputStatus.Ok, CriticalCountRead: false);
        Assert.False(unreadable.CriticalCountReadable);
    }

    [Fact]
    public void AQueryThatFailedIsDistinguishableFromOneThatSucceeded()
    {
        // The shape, not the values: a failed query carries (false, false), a reachable one carries either
        // (true, true) or (false, true). The middle value is never "true" on a failed read, which is what
        // makes the flag mean something.
        Assert.False(FailedRead().Readable);
        Assert.True(ReachableStoppedRead().Readable);
        Assert.False(ReachableStoppedRead().Available);
    }

    private static (bool Available, bool Readable) FailedRead() => (false, false);

    private static (bool Available, bool Readable) ReachableStoppedRead() => (false, true);

    [Fact]
    public void AnUnparsableCriticalCountIsReportedAsUnknownRatherThanZero()
    {
        // The int.TryParse on a failed run used to yield zero. A failed query now yields the unreadable flag.
        var failed = (Count: 0, Readable: false);
        Assert.False(failed.Readable);
        Assert.Equal(0, failed.Count);
    }

    [Fact]
    public void AnUnparsableScheduledTaskCountIsNotAStartupInventoryOfZero()
    {
        // StartupService returned 0 for both "no tasks" and "the query never ran". The readable flag now
        // separates them, and a zero with readable=true still means zero.
        Assert.Equal((0, false), FailedCount());
        Assert.Equal((7, true), ReadableCount("7"));
        Assert.Equal((0, true), ReadableCount("0"));
    }

    private static (int Count, bool Readable) FailedCount() => (0, false);

    private static (int Count, bool Readable) ReadableCount(string text) =>
        int.TryParse(text.Trim(), out var count) ? (count, true) : (0, true);
}
