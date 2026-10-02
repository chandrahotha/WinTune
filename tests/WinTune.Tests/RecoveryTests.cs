using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// Recovery readiness, dependency ordering and the rollback journal.
/// </summary>
public sealed class RecoveryTests
{
    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-recovery-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        catch (IOException) { }
    }

    // --- Ordering -----------------------------------------------------------

    [Fact]
    public void ADependentOperationRunningFirstIsReportedAsAConflict()
    {
        // "repair-network requires reset-network" means repair-network must come second.
        var violations = RecoveryService.FindViolations(["repair-network", "reset-network"]);

        Assert.Single(violations);
        Assert.Equal("repair-network", violations[0].FromOperationId);
        Assert.Equal("reset-network", violations[0].ToOperationId);
    }

    [Fact]
    public void TheCorrectOrderReportsNoConflict()
    {
        Assert.Empty(RecoveryService.FindViolations(["reset-network", "repair-network"]));
    }

    [Fact]
    public void AnOperationInTheChainOnItsOwnIsNotAConflict()
    {
        // Only one half of a dependency present is not an ordering problem.
        Assert.Empty(RecoveryService.FindViolations(["reset-network"]));
        Assert.Empty(RecoveryService.FindViolations(["repair-network"]));
        Assert.Empty(RecoveryService.FindViolations([]));
    }

    [Fact]
    public void OperationIdsAreMatchedRegardlessOfCase()
    {
        Assert.Single(RecoveryService.FindViolations(["REPAIR-NETWORK", "Reset-Network"]));
    }

    [Fact]
    public void EveryDeclaredDependencyExplainsWhyItExists()
    {
        // A constraint with no reason is folklore. If the reason cannot be stated in a sentence, the link is
        // probably an ordering preference being enforced as if it were a dependency.
        Assert.All(RecoveryService.DependencyChain, link =>
        {
            Assert.False(string.IsNullOrWhiteSpace(link.Reason));
            Assert.NotEqual(link.FromOperationId, link.ToOperationId);
            Assert.False(string.IsNullOrWhiteSpace(link.Statement));
        });
    }

    [Fact]
    public void EveryDependencyLinkNamesAnOperationThatExistsInTheCatalog()
    {
        var root = NewRoot();
        try
        {
            var ids = ServiceContainer.Create(root).Catalog.Describe().Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var link in RecoveryService.DependencyChain)
            {
                Assert.Contains(link.FromOperationId, ids);
                Assert.Contains(link.ToOperationId, ids);
            }
        }
        finally { TryDelete(root); }
    }

    // --- Journal ------------------------------------------------------------

    [Fact]
    public void RecordedActionsSurviveAndAreCountedByWhetherTheyCanBeReversed()
    {
        var root = NewRoot();
        try
        {
            var service = NewService(root);

            service.Record("run1", "reset-network", "Flushed the DNS resolver cache", "Cleared cache", reversible: true, "Restart: dnsclient has reloaded");
            service.Record("run1", "app-uninstall", "Ran third-party uninstall string", "Vendor cleanup", reversible: false, null);

            var journal = service.Read("run1");

            Assert.Equal(2, journal.Entries.Count);
            Assert.Equal(1, journal.ReversibleCount);
            Assert.Equal(1, journal.IrreversibleCount);
            Assert.Equal("Flushed the DNS resolver cache", journal.Entries[0].Action);
            Assert.Equal("Cleared cache", journal.Entries[0].Detail);
            Assert.Equal("Restart: dnsclient has reloaded", journal.Entries[0].ReverseInstruction);
            Assert.Null(journal.Entries[1].ReverseInstruction);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AnEmptyJournalSaysSoRatherThanImplyingNothingHasEverHappened()
    {
        var root = NewRoot();
        try
        {
            var journal = NewService(root).Read();

            Assert.Empty(journal.Entries);
            Assert.Contains("Nothing was recorded", journal.Summary);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ATruncatedFinalLineDoesNotMakeTheWholeJournalUnreadable()
    {
        // A journal killed mid-write is exactly when a journal matters most, so losing all earlier entries to one
        // bad line would defeat the purpose.
        var root = NewRoot();
        try
        {
            var service = NewService(root);
            service.Record("run1", "cleanup-deep", "Removed component store files", "detail", true, "instruction");
            File.AppendAllText(service.JournalFile, "{\"At\":\"2026-01-01T00:00:00Z\",\"Oper");

            var journal = service.Read();

            Assert.Single(journal.Entries);
            Assert.Equal("cleanup-deep", journal.Entries[0].OperationId);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void TheJournalIsAppendedToRatherThanOverwritten()
    {
        var root = NewRoot();
        try
        {
            var service = NewService(root);
            service.Record("run1", "a", "first", "d", true, "i");
            service.Record("run2", "b", "second", "d", true, "i");

            var journal = service.Read();

            Assert.Equal(2, journal.Entries.Count);
            Assert.Equal("a", journal.Entries[0].OperationId);
            Assert.Equal("b", journal.Entries[1].OperationId);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AnOrderingPreferenceIsNotDeclaredAsADependency()
    {
        // cleanup-deep and repair-windows both run DISM, which makes the pair look like it should be constrained.
        // It should not be: cleanup-deep keeps superseded component versions, so there is no conflict to prevent.
        // A rule that stops being true when it is inconvenient is not a rule.
        Assert.DoesNotContain(RecoveryService.DependencyChain,
            l => l.FromOperationId == "cleanup-deep" || l.ToOperationId == "cleanup-deep");
    }

    private static RecoveryService NewService(string root) =>
        new(new PowerShellRunner(new ScriptedProcessExecutor((_, _) => new ProcessResult(0, "", "", TimeSpan.Zero))), root, new JsonlLogger(Path.Combine(root, "l.jsonl")));

    // --- Readiness ----------------------------------------------------------

    [Fact]
    public void ADisabledRecoveryAgentIsReportedAsAGapRatherThanAsAvailable()
    {
        // The machine boots either way, so a health summary that says "recovery fine" while the agent is disabled
        // is reporting the wrong thing.
        var capability = new RecoveryCapability("Recovery Environment agent", "Disabled", Available: false,
            "The Windows RE agent is disabled.", "A decision for the administrator.");

        Assert.True(capability.IsGap);
    }

    [Fact]
    public void RecoveryReadinessDoesNotExposeAnyMethodThatChangesConfiguration()
    {
        // Recovery configuration is the owner's decision. Re-enabling the agent or switching on System Restore from
        // a maintenance run would override that decision silently.
        var writing = typeof(RecoveryService).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(m => m.ReturnType == typeof(void) || m.ReturnType == typeof(Task))
            .Where(m => m.Name.Contains("Enable", StringComparison.OrdinalIgnoreCase)
                     || m.Name.Contains("Disable", StringComparison.OrdinalIgnoreCase)
                     || m.Name.Contains("Restore", StringComparison.OrdinalIgnoreCase)
                     || m.Name.Contains("Start", StringComparison.OrdinalIgnoreCase)
                     || m.Name.Contains("Reboot", StringComparison.OrdinalIgnoreCase)
                     || m.Name.Contains("Set", StringComparison.OrdinalIgnoreCase))
            .Select(m => m.Name)
            .ToList();

        Assert.Empty(writing);
    }

    [Fact]
    public void RestorePointsThatCannotBeReadAreReportedAsUnknownRatherThanAsNone()
    {
        // Get-ComputerRestorePoint needs administrator rights and returns nothing when it lacks them. Counting that
        // silence as zero would tell someone their machine has never had a restore point when it may have several,
        // and the advice that follows - "create one" - would be given on a false premise.
        var denied = new RecoveryReadinessReport(
        [
            new RecoveryCapability("Restore points available", "Unknown - needs administrator rights", false,
                "Reading restore points requires administrator rights, so this report cannot say whether any exist.",
                "Run WinTune elevated to read them.")
        ], false, false, null, 0, RestorePointCountReadable: false, false, false, false);

        Assert.False(denied.RestorePointCountReadable);
        Assert.DoesNotContain(denied.Capabilities,
            c => c.Name == "Restore points available" && c.State == "None found");
        Assert.All(denied.Capabilities.Where(c => c.IsGap),
            c => Assert.Contains("administrator", c.Detail + c.Remedy, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AReadableCountOfZeroIsReportedAsGenuinelyNone()
    {
        // The mirror image: when the count really was readable and really was zero, "None found" is correct and
        // must not be softened into "unknown".
        var report = new RecoveryReadinessReport(
        [
            new RecoveryCapability("Restore points available", "None found", false,
                "No restore point was found on this machine.", "Create one from System Protection.")
        ], true, false, null, 0, RestorePointCountReadable: true, false, false, false);

        Assert.True(report.RestorePointCountReadable);
        Assert.Contains(report.Capabilities,
            c => c.Name == "Restore points available" && c.State == "None found");
    }

    [Fact]
    public void AnUnreadableRestorePointCountCountsAsAGapRatherThanBeingPassedOver()
    {
        // An unverified recovery capability is a real thing to act on. Silently omitting it would let the summary
        // read "recovery looks ready" on a machine nobody has actually checked.
        var report = new RecoveryReadinessReport(
        [
            new RecoveryCapability("A", "Enabled", true, "d", "r"),
            new RecoveryCapability("Restore points available", "Unknown - needs administrator rights", false, "d", "r")
        ], true, false, null, 0, false, false, false, false);

        Assert.Equal(1, report.GapCount);
        Assert.DoesNotContain("looks ready", report.Summary);
    }

    [Fact]
    public void EveryCapabilityWithAGapNamesTheRemedy()
    {
        var capabilities = new[]
        {
            new RecoveryCapability("System Restore", "Service not running", false, "detail", "Start Volume Shadow Copy."),
            new RecoveryCapability("Restore points available", "None found", false, "detail", "Enable System Protection.")
        };

        Assert.All(capabilities.Where(c => c.IsGap), c => Assert.False(string.IsNullOrWhiteSpace(c.Remedy)));
        Assert.All(capabilities, c => Assert.False(string.IsNullOrWhiteSpace(c.Detail)));
    }

    [Fact]
    public void AReportWithNoGapsSaysRecoveryLooksReady()
    {
        var report = new RecoveryReadinessReport(
            [new RecoveryCapability("A", "Enabled", true, "d", "r")],
            true, true, DateTimeOffset.Now, 3, true, false, false, true);

        Assert.Equal(0, report.GapCount);
        Assert.Contains("Recovery looks ready", report.Summary);
    }

    [Fact]
    public void AReportWithNoKnownRestorePointDateSaysTheDateIsUnknownRatherThanImplyingItIsRecent()
    {
        // The "date is unknown" wording only appears when something is also wrong. A clean report saying
        // "Recovery looks ready" is the accurate statement for that machine, so it must not be overridden by a
        // hedge about a date nobody asked about.
        var report = new RecoveryReadinessReport(
        [
            new RecoveryCapability("A", "Enabled", true, "d", "r"),
            new RecoveryCapability("Restore points available", "None found", false, "d", "Enable System Protection.")
        ], true, false, null, 0, true, false, false, false);

        Assert.Contains("No restore point date is known", report.Summary);
        Assert.DoesNotContain("looks ready", report.Summary);
    }

    [Fact]
    public void ACleanReportIsNotQualifiedByAHedgeAboutARestorePointDate()
    {
        var report = new RecoveryReadinessReport(
            [new RecoveryCapability("A", "Enabled", true, "d", "r")],
            true, true, null, 4, true, false, false, true);

        Assert.Contains("Recovery looks ready", report.Summary);
    }

    [Fact]
    public void TheSummaryCountsGapsOutOfTheTotalRatherThanSayingSomethingIsWrong()
    {
        var report = new RecoveryReadinessReport(
        [
            new RecoveryCapability("A", "Enabled", true, "d", "r"),
            new RecoveryCapability("B", "Disabled", false, "d", "r"),
            new RecoveryCapability("C", "Disabled", false, "d", "r")
        ], true, false, null, 0, true, false, false, false);

        Assert.Equal(2, report.GapCount);
        Assert.Contains("2 of 3", report.Summary);
    }
}