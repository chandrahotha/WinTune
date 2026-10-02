using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// Conditional execution, maintenance windows and restart coordination.
/// </summary>
/// <remarks>
/// The property that matters most here is fail-closed. These decisions are made by a scheduled task with nobody
/// watching, so "assume it is fine" is the one answer that must not be possible — whether the condition is
/// false, unparseable, or unsupported, the step is skipped rather than run.
/// </remarks>
public sealed class AutomationPolicyTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-auto-{Guid.NewGuid():N}");




    private static ConditionEvaluator Evaluator(
        MaintenancePolicy policy,
        long free = 100_000_000_000,
        bool rebootPending = false,
        bool onAc = true,
        bool diskFault = false) =>
        new(policy, () => free, () => rebootPending, () => onAc, () => diskFault);

    // --- Conditions --------------------------------------------------------

    [Fact]
    public void FreeSpaceConditionPassesWhenThereIsEnough()
    {
        var outcomes = Evaluator(MaintenancePolicy.Unrestricted)
            .Evaluate([new StepCondition(StepConditionKind.FreeSpaceAboveBytes, "50000000000")], DateTimeOffset.Now);

        Assert.True(outcomes[0].Passed);
    }

    [Fact]
    public void FreeSpaceConditionFailsWhenThereIsNotEnough()
    {
        var outcomes = Evaluator(MaintenancePolicy.Unrestricted, free: 1_000_000)
            .Evaluate([new StepCondition(StepConditionKind.FreeSpaceAboveBytes, "50000000000")], DateTimeOffset.Now);

        Assert.False(outcomes[0].Passed);
        Assert.Contains("required", outcomes[0].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnUnreadableVolumeIsNotTreatedAsZeroFreeSpace()
    {
        // Negative is the "could not read" signal. Reporting it as 0 free would skip every space-gated step for
        // the wrong reason and, worse, would look like the machine is full.
        var outcomes = Evaluator(MaintenancePolicy.Unrestricted, free: -1)
            .Evaluate([new StepCondition(StepConditionKind.FreeSpaceAboveBytes, "1")], DateTimeOffset.Now);

        Assert.True(outcomes[0].CouldNotEvaluate);
        Assert.False(outcomes[0].Passed);
        Assert.False(ConditionEvaluator.AllPassed(outcomes));
    }

    [Fact]
    public void AMalformedArgumentIsRefusedRatherThanIgnored()
    {
        var outcomes = Evaluator(MaintenancePolicy.Unrestricted)
            .Evaluate([new StepCondition(StepConditionKind.FreeSpaceAboveBytes, "plenty")], DateTimeOffset.Now);

        Assert.False(outcomes[0].Passed);
        Assert.Contains("not a byte count", outcomes[0].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoPendingRebootConditionTracksThePendingState()
    {
        var pending = Evaluator(MaintenancePolicy.Unrestricted, rebootPending: true)
            .Evaluate([new StepCondition(StepConditionKind.NoPendingReboot, "")], DateTimeOffset.Now);
        var clear = Evaluator(MaintenancePolicy.Unrestricted)
            .Evaluate([new StepCondition(StepConditionKind.NoPendingReboot, "")], DateTimeOffset.Now);

        Assert.False(pending[0].Passed);
        Assert.True(clear[0].Passed);
    }

    [Fact]
    public void OnAcPowerConditionFailsOnBattery()
    {
        var onBattery = Evaluator(MaintenancePolicy.Unrestricted, onAc: false)
            .Evaluate([new StepCondition(StepConditionKind.OnAcPower, "")], DateTimeOffset.Now);

        Assert.False(onBattery[0].Passed);
        Assert.Contains("battery", onBattery[0].Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DiskFaultConditionFailsWhenADiskReportsAFault()
    {
        var faulty = Evaluator(MaintenancePolicy.Unrestricted, diskFault: true)
            .Evaluate([new StepCondition(StepConditionKind.NoDiskFault, "")], DateTimeOffset.Now);

        Assert.False(faulty[0].Passed);
    }

    [Fact]
    public void AllConditionsMustPassForAStepToRun()
    {
        var evaluator = Evaluator(MaintenancePolicy.Unrestricted, onAc: false);
        var outcomes = evaluator.Evaluate(
        [
            new StepCondition(StepConditionKind.FreeSpaceAboveBytes, "1"),
            new StepCondition(StepConditionKind.OnAcPower, "")
        ], DateTimeOffset.Now);

        Assert.True(outcomes[0].Passed);
        Assert.False(outcomes[1].Passed);
        Assert.False(ConditionEvaluator.AllPassed(outcomes));
    }

    [Fact]
    public void NoConditionsMeansEverythingPasses()
    {
        var outcomes = Evaluator(MaintenancePolicy.Unrestricted).Evaluate([], DateTimeOffset.Now);

        Assert.Empty(outcomes);
        Assert.True(ConditionEvaluator.AllPassed(outcomes));
    }

    // --- Windows -----------------------------------------------------------

    [Fact]
    public void AWindowAdmitsTheTimesInsideIt()
    {
        var window = new MaintenanceWindow(1, new TimeSpan(22, 0, 0), new TimeSpan(2, 0, 0));
        var monday = new DateTimeOffset(2026, 10, 5, 23, 0, 0, TimeSpan.Zero);
        var tuesday = new DateTimeOffset(2026, 10, 6, 1, 0, 0, TimeSpan.Zero);

        Assert.True(window.Contains(monday));
        Assert.True(window.Contains(tuesday));
    }

    [Fact]
    public void AWindowEndingBeforeItStartsIsTreatedAsCrossingMidnight()
    {
        // "Between 10pm and 2am" is how everyone means it. Treating it as empty would mean the window never
        // opens and scheduled maintenance silently never runs.
        var window = new MaintenanceWindow(1, new TimeSpan(22, 0, 0), new TimeSpan(2, 0, 0));

        Assert.True(window.Contains(new DateTimeOffset(2026, 10, 5, 22, 30, 0, TimeSpan.Zero)));
        // The early hours belong to the night that began on the declared day, so Monday's window reaches into
        // Tuesday. Monday 01:30 is Tuesday-night territory and belongs to Sunday's window instead.
        Assert.True(window.Contains(new DateTimeOffset(2026, 10, 6, 1, 30, 0, TimeSpan.Zero)));
        Assert.False(window.Contains(new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.Zero)));
    }

[Fact]
    public void AWindowOnAnotherDayDoesNotAdmit()
    {
        var window = new MaintenanceWindow(1, new TimeSpan(9, 0, 0), new TimeSpan(17, 0, 0));

        // 2026-10-05 is a Monday, 2026-10-07 a Wednesday.
        Assert.True(window.Contains(new DateTimeOffset(2026, 10, 5, 10, 0, 0, TimeSpan.Zero)));
        Assert.False(window.Contains(new DateTimeOffset(2026, 10, 7, 10, 0, 0, TimeSpan.Zero)));
        // A same-day window must not spill past its end time.
        Assert.False(window.Contains(new DateTimeOffset(2026, 10, 5, 18, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void AWindowThatCrossesMidnightDoesNotWrapAllTheWayAround()
    {
        // Monday 22:00-02:00 must not admit Wednesday 01:00 just because 01:00 is inside the time range.
        var window = new MaintenanceWindow(1, new TimeSpan(22, 0, 0), new TimeSpan(2, 0, 0));

        Assert.False(window.Contains(new DateTimeOffset(2026, 10, 7, 1, 0, 0, TimeSpan.Zero)));
        Assert.False(window.Contains(new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.Zero)));
    }

    [Theory]
    [InlineData(7, 9, 17, "day")]
    [InlineData(-1, 9, 17, "day")]
    [InlineData(1, 9, 9, "same")]
    public void AnUnusableWindowIsRejectedWithAReason(int day, int startHour, int endHour, string reasonFragment)
    {
        var problem = MaintenanceWindow.Validate(day, TimeSpan.FromHours(startHour), TimeSpan.FromHours(endHour));

        Assert.NotNull(problem);
        Assert.Contains(reasonFragment, problem!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EnforcedWithNoWindowsIsClosedRatherThanOpen()
    {
        var policy = new MaintenancePolicy(Enforced: true, [], false);

        // "No windows" usually means the policy was lost. Answering true would run unattended with no gate.
        Assert.False(policy.IsInsideWindow(DateTimeOffset.Now));
        Assert.False(policy.IsOpen(DateTimeOffset.Now));
        Assert.Contains("none are configured", policy.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnenforcedPolicyIsAlwaysOpen()
    {
        var policy = MaintenancePolicy.Unrestricted;

        Assert.True(policy.IsOpen(DateTimeOffset.Now));
        Assert.Contains("not enforced", policy.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheClosedPolicyBlocksEverything()
    {
        // Used when a stored policy cannot be read. The failure direction has to be "stop", not "run".
        Assert.False(MaintenancePolicy.Closed.IsOpen(DateTimeOffset.Now));
    }

    [Fact]
    public void AWindowConditionIsEvaluatedAgainstThePolicy()
    {
        var policy = new MaintenancePolicy(true, [new MaintenanceWindow(1, new TimeSpan(9, 0, 0), new TimeSpan(17, 0, 0))], false);
        var evaluator = Evaluator(policy);

        var monday = evaluator.Evaluate([new StepCondition(StepConditionKind.WithinMaintenanceWindow, "")],
            new DateTimeOffset(2026, 10, 5, 10, 0, 0, TimeSpan.Zero));
        var wednesday = evaluator.Evaluate([new StepCondition(StepConditionKind.WithinMaintenanceWindow, "")],
            new DateTimeOffset(2026, 10, 7, 10, 0, 0, TimeSpan.Zero));

        Assert.True(monday[0].Passed);
        Assert.False(wednesday[0].Passed);
    }

    // --- Stored policy -----------------------------------------------------

    [Fact]
    public void AStoredPolicyRoundTrips()
    {
        var root = NewRoot();
        try
        {
            var service = new MaintenancePolicyService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));
            service.Save(true, false, [(1, "22:00:00", "02:00:00"), (3, "01:00:00", "05:00:00")]);

            var (policy, failed) = new MaintenancePolicyService(root, new JsonlLogger(Path.Combine(root, "l.jsonl"))).Read();

            Assert.False(failed);
            Assert.True(policy.Enforced);
            Assert.Equal(2, policy.Windows.Count);
            Assert.Contains("Monday", policy.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ACorruptStoredPolicyFailsClosed()
    {
        // The whole point: an unreadable policy must stop unattended work, not permit it.
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "maintenance-policy.json"), "{ not json");
            var service = new MaintenancePolicyService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));

            var (policy, failed) = service.Read();

            Assert.True(failed);
            Assert.True(policy.Enforced);
            Assert.False(policy.IsOpen(DateTimeOffset.Now));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AMissingStoredPolicyIsUnrestrictedRatherThanAFailure()
    {
        var root = NewRoot();
        try
        {
            var service = new MaintenancePolicyService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));

            var (policy, failed) = service.Read();

            Assert.False(failed);
            Assert.False(policy.Enforced);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AnInvalidWindowIsRefusedRatherThanStored()
    {
        var root = NewRoot();
        try
        {
            var service = new MaintenancePolicyService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));

            var result = service.Save(true, false, [(9, "10:00:00", "12:00:00")]);

            Assert.Equal(OperationResultKind.Failed, result.Kind);
            Assert.False(File.Exists(service.PolicyFile));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void DeclaredWindowsAreValidatedOnRead()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var service = new MaintenancePolicyService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));
            File.WriteAllText(service.WindowsFile,
                """[{"DayOfWeek":1,"Start":"22:00:00","End":"02:00:00"},{"DayOfWeek":9,"Start":"01:00:00","End":"05:00:00"}]""");

            var (windows, requiresAc, problem) = service.ReadDeclaredWindows();

            // One window is invalid, so none are accepted. A partially-applied policy would be worse than none.
            Assert.NotNull(problem);
            Assert.Empty(windows);
            Assert.False(requiresAc);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ValidDeclaredWindowsAreAccepted()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var service = new MaintenancePolicyService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));
            File.WriteAllText(service.WindowsFile,
                """[{"DayOfWeek":1,"Start":"22:00:00","End":"02:00:00"},{"DayOfWeek":3,"Start":"01:00:00","End":"05:00:00","RequiresAcPower":true}]""");

            var (windows, requiresAc, problem) = service.ReadDeclaredWindows();

            Assert.Null(problem);
            Assert.Equal(2, windows.Count);
            Assert.True(requiresAc);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AMissingWindowsFileIsReportedRatherThanTreatedAsNoWindows()
    {
        var root = NewRoot();
        try
        {
            var service = new MaintenancePolicyService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));

            var (windows, _, problem) = service.ReadDeclaredWindows();

            Assert.Empty(windows);
            Assert.NotNull(problem);
        }
        finally { TryDelete(root); }
    }

    // --- Restart coordination ---------------------------------------------

    private static RebootCoordinator NewCoordinator(string root) =>
        new(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));

    [Fact]
    public void DeferredWorkIsRecordedSoItCanSurviveTheRestartItWaitsFor()
    {
        var root = NewRoot();
        try
        {
            var coordinator = NewCoordinator(root);
            coordinator.Record(new ResumeJournal("run-1", "safe", ["cleanup-deep", "storage-analyze"], "restart pending", DateTimeOffset.UtcNow));

            var (journal, failed) = NewCoordinator(root).Peek();

            Assert.False(failed);
            Assert.NotNull(journal);
            Assert.Equal(2, journal!.RemainingOperationIds.Count);
            Assert.Equal("safe", journal.RunbookName);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void TakingTheRecordClearsItSoARunCannotResumeTwice()
    {
        var root = NewRoot();
        try
        {
            var coordinator = NewCoordinator(root);
            coordinator.Record(new ResumeJournal("run-1", "safe", ["cleanup-deep"], "restart pending", DateTimeOffset.UtcNow));

            var (taken, failed, stale) = coordinator.Take();

            Assert.False(failed);
            Assert.False(stale);
            Assert.NotNull(taken);
            Assert.Equal(1, taken!.Attempt);

            var (again, _) = coordinator.Peek();
            Assert.Null(again);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AStaleRecordIsDiscardedRatherThanRun()
    {
        // Resuming week-old maintenance because someone rebooted for an unrelated reason is not what anybody
        // asked for.
        var root = NewRoot();
        try
        {
            var coordinator = NewCoordinator(root);
            coordinator.Record(new ResumeJournal("run-1", "safe", ["cleanup-deep"], "restart pending",
                DateTimeOffset.UtcNow.AddDays(-30)));

            var (taken, failed, stale) = coordinator.Take();

            Assert.False(failed);
            Assert.True(stale);
            Assert.Null(taken);
            var (after, _) = coordinator.Peek();
            Assert.Null(after);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AFinishedRecordIsNotResumed()
    {
        var root = NewRoot();
        try
        {
            var coordinator = NewCoordinator(root);
            coordinator.Record(new ResumeJournal("run-1", "safe", ["cleanup-deep"], "done", DateTimeOffset.UtcNow, RunPhase.Completed));

            var (taken, _, stale) = coordinator.Take();

            Assert.Null(taken);
            Assert.False(stale);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void DeferringAgainIncrementsTheAttemptSoRepeatedRestartsAreVisible()
    {
        var root = NewRoot();
        try
        {
var coordinator = NewCoordinator(root);
            var journal = new ResumeJournal("run-1", "safe", ["cleanup-deep"], "first", DateTimeOffset.UtcNow);

            coordinator.DeferAgain(journal, "restart still pending");
            var (afterFirst, _) = coordinator.Peek();
            coordinator.DeferAgain(afterFirst!, "restart still pending again");
            coordinator.DeferAgain(afterFirst!, "and again");

            var (read, _) = coordinator.Peek();
            // Deferring again increments from the record passed in, so a real caller re-reads between attempts.
            Assert.Equal(3, read!.Attempt);
            Assert.Equal("and again", read.Reason);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ACorruptResumeRecordIsReportedRatherThanRun()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var coordinator = NewCoordinator(root);
            File.WriteAllText(coordinator.JournalFile, "{ not json");

            var (journal, failed) = coordinator.Peek();

            Assert.True(failed);
            Assert.Null(journal);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void NoRecordIsNotAFailure()
    {
        var root = NewRoot();
        try
        {
            var (journal, failed) = NewCoordinator(root).Peek();

            Assert.Null(journal);
            Assert.False(failed);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void TheMaxResumeAgeIsTwoDays()
    {
        Assert.Equal(TimeSpan.FromDays(2), RebootCoordinator.DefaultMaxAge);
    }

    [Fact]
    public async Task ARebootStatusSummaryAgreesWithWhatItLogged()
    {
        var root = NewRoot();
        try
        {
            var coordinator = NewCoordinator(root);
            // A separate log file from the coordinator's: two JsonlLogger instances writing the same path
            // contend for the same handle, which makes the assertion below depend on file locking.
            var ctx = new OperationContext("probe", new JsonlLogger(Path.Combine(root, "probe-context.jsonl")));

            var result = await coordinator.DiagnoseAsync(ctx, CancellationToken.None);

            // The pending state is read inside the operation and this machine's value can change between calls,
            // so the property under test is internal consistency rather than agreement with a second read: the
            // summary must not contradict the line the operation just logged.
            var saidPending = ctx.Events.Any(e => e.Message.Contains("restart queued", StringComparison.OrdinalIgnoreCase));
            var saidNotPending = ctx.Events.Any(e => e.Message.Contains("No restart is pending", StringComparison.OrdinalIgnoreCase));
            Assert.True(saidPending ^ saidNotPending,
                $"events={ctx.Events.Count} pending={saidPending} notPending={saidNotPending} :: " +
                string.Join(" | ", ctx.Events.Select(e => e.Message)));

            if (saidPending)
                Assert.DoesNotContain("No restart is pending", result.Summary, StringComparison.OrdinalIgnoreCase);
            else
                Assert.Contains("No restart is pending", result.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch { }
    }
}
