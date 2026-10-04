using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// Crash/hardware-error parsing, Windows support-lifecycle lookup, and the isolation guarantee that replaced
/// the engine's process-wide static registries.
/// </summary>
/// <remarks>
/// The parsing here is the part worth testing hard. Windows overloads event id 1001 for bug checks, application
/// crashes and unexpected shutdowns, so a parser that cannot tell them apart reports a confident number that
/// means nothing — and a parser that grabs the wrong field reports a dump path with no drive letter, which sends
/// the user looking for a file that does not exist.
/// </remarks>
public sealed class DiagnosticsParsingTests
{
    private const string BugCheckMessage =
        "The computer has rebooted from a bugcheck.  The bugcheck was: 0x9F (DRIVER_POWER_STATE_FAILURE), " +
        "a driver has reported an invalid IRP.  Bucket ID: 0x1A2B3C4D.  Dump file was written to " +
        "C:\\Windows\\Minidump\\071025-12345.dmp.";

    private static string EventJson(string message, string time = "2026-07-10T05:23:00Z") =>
        $$"""[{"TimeCreated":"{{time}}","Id":1001,"ProviderName":"BugCheck","Message":{{System.Text.Json.JsonSerializer.Serialize(message)}}}]""";

    // --- Event id 1001 discrimination ---------------------------------------

    [Fact]
    public void BugCheck_IsDistinguishedFromAnApplicationCrash()
    {
        var appCrash = EventJson("Faulting application name: chrome.exe, version: 120.0.0.1");

        var parsed = CrashDiagnosticsService.ParseBugCheckEvents(appCrash, DateTimeOffset.Now).Events.ToList();

        // These are different problems with different fixes, so the count of one must never inflate the other.
        Assert.Single(parsed);
        Assert.False(parsed[0].IsBugCheck);
        Assert.True(parsed[0].IsApplicationCrash);
    }

    [Fact]
    public void UnexpectedShutdown_IsNotCountedAsEitherCrashKind()
    {
        var parsed = CrashDiagnosticsService
            .ParseBugCheckEvents(EventJson("The previous system shutdown was unexpected."), DateTimeOffset.Now)
            .Events.ToList();

        Assert.True(parsed[0].IsSystemCrash);
        Assert.False(parsed[0].IsBugCheck);
        Assert.False(parsed[0].IsApplicationCrash);
    }

    [Fact]
    public void BugCheck_ReadsTheStopCodeAndItsSymbolicName()
    {
        var parsed = CrashDiagnosticsService.ParseBugCheckEvents(EventJson(BugCheckMessage), DateTimeOffset.Now).Events.Single();

        var bug = Assert.IsType<BugCheckEvent>(parsed.BugCheck);
        Assert.Equal("0x9F", bug.StopCode);
        Assert.Equal("DRIVER_POWER_STATE_FAILURE", bug.StopName);
    }

    [Fact]
    public void BugCheck_KeepsTheDriveLetterOnTheDumpPath()
    {
        // The defect this guards: matching the first backslash after "dump" yields "\Windows\Minidump\...",
        // which is a path that cannot exist and sends the user hunting for a file Windows never wrote.
        var parsed = CrashDiagnosticsService.ParseBugCheckEvents(EventJson(BugCheckMessage), DateTimeOffset.Now).Events.Single();

        Assert.Equal(@"C:\Windows\Minidump\071025-12345.dmp", parsed.BugCheck!.DumpFile);
    }

    [Fact]
    public void BugCheck_ReadsTheBucketIdThatGroupsRelatedCrashes()
    {
        var parsed = CrashDiagnosticsService.ParseBugCheckEvents(EventJson(BugCheckMessage), DateTimeOffset.Now).Events.Single();

        Assert.Equal("0x1A2B3C4D", parsed.BugCheck!.BucketId);
    }

    [Fact]
    public void BugCheck_WithoutADumpRecordsNoPathRatherThanAGuess()
    {
        var parsed = CrashDiagnosticsService
            .ParseBugCheckEvents(EventJson("The computer has rebooted from a bugcheck. The bugcheck was: 0xC0000005."), DateTimeOffset.Now)
            .Events.Single();

        Assert.Null(parsed.BugCheck!.DumpFile);
    }

    [Fact]
    public void MalformedEventLogOutputIsReportedAsMalformedNotAsNoCrashes()
    {
        // Output can be malformed for ordinary reasons - a changed script, a truncated pipe - so this is a
        // reachable failure rather than a hypothetical. Reporting it as zero events would tell a user whose
        // machine is crashing that their crash history is empty.
        var parsed = CrashDiagnosticsService.ParseBugCheckEvents("{not json", DateTimeOffset.Now);

        Assert.Equal(QueryOutputStatus.Malformed, parsed.Status);
        Assert.Empty(parsed.Events);
        Assert.NotNull(parsed.Detail);
    }

    [Fact]
    public void AnUnreadableCrashHistorySaysSoRatherThanClaimingNoCrashes()
    {
        var summary = new CrashSummary([], 0, 0, 0, null, 30, QueryOutputStatus.Malformed);

        Assert.True(summary.IsUnreadable);
        Assert.False(summary.HasCrashes);
        // Both flags are true-able independently: no crashes found, and unable to look.
        Assert.Contains("could not be read", summary.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("No bug checks recorded", summary.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void AReadableCrashHistoryWithNoEventsStillSaysNoBugChecks()
    {
        var summary = new CrashSummary([], 0, 0, 0, null, 30, QueryOutputStatus.Ok);

        Assert.False(summary.IsUnreadable);
        Assert.Contains("No bug checks recorded", summary.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnreadableHardwareLogIsNotReportedAsNoHardwareErrors()
    {
        var summary = new HardwareErrorSummary([], [], 30, QueryOutputStatus.Malformed);

        Assert.True(summary.IsUnreadable);
        Assert.Contains("could not be read", summary.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("No hardware errors", summary.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void MalformedWheaOutputIsReportedAsMalformed()
    {
        var parsed = CrashDiagnosticsService.ParseHardwareErrors("[[[", DateTimeOffset.Now);

        Assert.Equal(QueryOutputStatus.Malformed, parsed.Status);
        Assert.Empty(parsed.Events);
    }

    [Fact]
    public void AnEmptyEventLogIsEmptyRatherThanMalformed()
    {
        // The WHEA log is empty on most machines. That is a real answer, not a fault, and the two must not be
        // conflated or every healthy machine would report a query failure.
        var parsed = CrashDiagnosticsService.ParseHardwareErrors("", DateTimeOffset.Now);

        Assert.Equal(QueryOutputStatus.Empty, parsed.Status);
        Assert.NotEqual(QueryOutputStatus.Malformed, parsed.Status);
    }

    [Theory]
    // Windows records short stop codes routinely, so a two-digit code must be recognised.
    [InlineData("the bugcheck was: 0x9F", "0x9F")]
    [InlineData("the bugcheck was: 0x1A", "0x1A")]
    [InlineData("the bugcheck was: 0xC0000005", "0xC0000005")]
    // A single hex digit is not a stop code shape, and an over-long token is a hash, not a stop code.
    [InlineData("bucket 0x1 was recorded", null)]
    [InlineData("bucket 0x123456789ABC was recorded", null)]
    public void StopCode_RecognisesTheShapesWindowsActuallyWrites(string text, string? expected)
    {
        Assert.Equal(expected, CrashDiagnosticsService.ExtractStopCode(text));
    }

    [Fact]
    public void StopCode_PrefersTheRealCodeOverTheBucketIdInTheSameMessage()
    {
        // Both are the same shape and the bucket id appears later; taking the first is what makes this correct.
        Assert.Equal("0x9F", CrashDiagnosticsService.ExtractStopCode(BugCheckMessage));
    }

    // --- WHEA clustering ---------------------------------------------------

    private static HardwareErrorEvent Error(string component, int day) =>
        new(new DateTimeOffset(2026, 7, day, 0, 0, 0, TimeSpan.Zero), component, "Corrected machine check", "detail", "PC");

    [Fact]
    public void HardwareErrors_AreGroupedSoRepeatsAreVisibleInsteadOfAveraged()
    {
        var clusters = CrashDiagnosticsService.ClusterHardwareErrors(
        [
            Error("Memory", 1), Error("Memory", 2), Error("Memory", 5), Error("Processor", 3)
        ]);

        // The point of clustering is that three memory faults read differently from one.
        Assert.Equal(2, clusters.Count);
        Assert.Equal("Memory", clusters[0].Component);
        Assert.Equal(3, clusters[0].Count);
        Assert.Equal("Processor", clusters[1].Component);
        Assert.Equal(1, clusters[1].Count);
    }

    [Fact]
    public void HardwareErrors_ReportTheFirstAndMostRecentDateForACluster()
    {
        var cluster = CrashDiagnosticsService.ClusterHardwareErrors([Error("Memory", 4), Error("Memory", 1), Error("Memory", 9)]).Single();

        Assert.Equal(1, cluster.First?.Day);
        Assert.Equal(9, cluster.MostRecent?.Day);
    }

    [Fact]
    public void HardwareErrors_IdentifyTheFailingComponentFromKnownMarkers()
    {
        Assert.Equal("PCIe", CrashDiagnosticsService.ComponentOf("PCIe Root Port error detected on device 3", 19));
        Assert.Equal("Memory", CrashDiagnosticsService.ComponentOf("A corrected error occurred in memory bank 2", 18));
    }

    [Fact]
    public void HardwareErrorSummary_WithNoEventsSaysSoRatherThanImplyingHealth()
    {
        var summary = new HardwareErrorSummary([], [], 30);

        Assert.False(summary.HasErrors);
        Assert.Contains("No hardware errors", summary.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void HardwareErrorEvents_CarryNoPredictionOfFailure()
    {
        // The product reports fault evidence, never a forecast. A test on the wording keeps a future
        // contributor from adding a "likelihood" to the finding.
        var summary = new HardwareErrorSummary([Error("Memory", 3)], [new HardwareErrorCluster("Memory", 1, null, null)], 30);

        Assert.DoesNotContain("fail", summary.Summary, StringComparison.OrdinalIgnoreCase);
    }

    // --- Recent System errors (BUG-021) -------------------------------------

    /// <summary>The stderr a fresh powershell.exe emits on every run, which is progress noise and not an error.</summary>
    private const string ClixmlNoise =
        "#< CLIXML\r\n<Objs Version=\"1.1.0.1\" T=\"System.Management.Automation.TextJson\">...</Objs>";

    private static (EventDiagnosticsService Service, OperationContext Context, string Log) EventService(
        Func<string, string, ProcessResult> respond)
    {
        var log = Path.Combine(Path.GetTempPath(), $"wintune-test-events-{Guid.NewGuid():N}.jsonl");
        var service = new EventDiagnosticsService(new PowerShellRunner(new ScriptedProcessExecutor(respond)));
        return (service, new OperationContext("test", new JsonlLogger(log)), log);
    }

    [Fact]
    public async Task AHealthyMachineWithNoRecentErrorsIsNotReportedAsAQueryFailure()
    {
        // BUG-021. Get-WinEvent exits 1 with empty stdout and nothing but CLIXML progress noise on stderr when
        // no event matches, exactly as it does for the crash and WHEA queries (BUG-001, BUG-002). The first
        // version of this diagnostic read that as "could not be queried", so every healthy machine was
        // reported as though its event log were broken.
        var (service, ctx, log) = EventService((_, _) => new ProcessResult(1, "", ClixmlNoise, TimeSpan.Zero));
        try
        {
            var result = await service.DiagnoseRecentErrorsAsync(ctx);

            Assert.Equal(OperationResultKind.Information, result.Kind);
            Assert.Contains("No recent System log errors", result.Summary, StringComparison.Ordinal);
            Assert.DoesNotContain(ctx.Events, e => e.Severity == DiagnosticSeverity.Warning);
        }
        finally { try { if (File.Exists(log)) File.Delete(log); } catch { } }
    }

    [Fact]
    public async Task UnparseableErrorOutputIsNeitherHealthyNorClaimedToBeCaptured()
    {
        // The query produced output but it could not be read, so events exist while their details do not. The
        // previous fallback claimed the details "were captured in the report", which was false whenever
        // parsing failed, and the healthy path claimed there were no errors at all.
        var (service, ctx, log) = EventService((_, _) => new ProcessResult(0, "{not json", "", TimeSpan.Zero));
        try
        {
            var result = await service.DiagnoseRecentErrorsAsync(ctx);

            Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
            Assert.Contains("could not be parsed", result.Summary, StringComparison.Ordinal);
            Assert.DoesNotContain("No recent System log errors", result.Summary, StringComparison.Ordinal);
            Assert.Contains(ctx.Events, e => e.Severity == DiagnosticSeverity.Warning && e.Message.Contains("could not parse", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(ctx.Findings, f => f.Title.Contains("Recent System errors detected", StringComparison.Ordinal));
        }
        finally { try { if (File.Exists(log)) File.Delete(log); } catch { } }
    }

    [Fact]
    public async Task RealErrorEventsAreLoggedPerEventWithProviderAndId()
    {
        const string json =
            "[{\"TimeCreated\":\"2026-07-10T05:23:00Z\",\"Id\":7031,\"ProviderName\":\"Service Control Manager\",\"Message\":\"The service terminated unexpectedly.\"}]";
        var (service, ctx, log) = EventService((_, _) => new ProcessResult(0, json, "", TimeSpan.Zero));
        try
        {
            var result = await service.DiagnoseRecentErrorsAsync(ctx);

            Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
            Assert.Contains(ctx.Events, e => e.Message.Contains("Event 7031 (Service Control Manager)", StringComparison.Ordinal));
            Assert.Contains(ctx.Findings, f => f.Title == "Recent System errors detected");
        }
        finally { try { if (File.Exists(log)) File.Delete(log); } catch { } }
    }

    [Fact]
    public async Task AQueryThatReallyFailsIsStillReportedAsUnavailable()
    {
        // The inverse guard: a genuinely broken query (real text on stderr) must not be read as "no errors".
        var (service, ctx, log) = EventService((_, _) => new ProcessResult(1, "", "Get-WinEvent : the event log service is not running", TimeSpan.Zero));
        try
        {
            var result = await service.DiagnoseRecentErrorsAsync(ctx);

            Assert.Equal(OperationResultKind.Information, result.Kind);
            Assert.Contains("unavailable", result.Summary, StringComparison.Ordinal);
            Assert.Contains(ctx.Events, e => e.Severity == DiagnosticSeverity.Warning);
            Assert.DoesNotContain("No recent System log errors", result.Summary, StringComparison.Ordinal);
        }
        finally { try { if (File.Exists(log)) File.Delete(log); } catch { } }
    }

    // --- Support lifecycle -------------------------------------------------

    [Fact]
    public void Support_ReportsABuildInsideItsWindowAsSupported()
    {
        var report = UpdateHealthService.AssessSupport(26100, "24H2", "Pro", new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(SupportStatus.Supported, report.Status);
        Assert.True(report.IsSupported);
    }

    [Fact]
    public void Support_ReportsAVersionPastItsEndDateAsEndOfSupport()
    {
        var report = UpdateHealthService.AssessSupport(22631, "22H2", "Pro", new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(SupportStatus.EndOfSupport, report.Status);
        Assert.False(report.IsSupported);
    }

    [Fact]
    public void Support_ReportsABuildThatIsNotInTheTableAsUnknownRatherThanSupported()
    {
        // Optimism here would be the failure mode: a build nobody has published an end date for is almost
        // always newer than the table, and calling it supported invents a security guarantee.
        var report = UpdateHealthService.AssessSupport(26999, "27H1", "Pro", new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(SupportStatus.Unknown, report.Status);
        Assert.False(report.IsSupported);
    }

    [Fact]
    public void Support_ReportsAMissingDisplayVersionAsUnknown()
    {
        var report = UpdateHealthService.AssessSupport(26100, null, null, DateTimeOffset.Now);

        Assert.Equal(SupportStatus.Unknown, report.Status);
    }

    [Fact]
    public void Support_UsesTheWindows10TableForPre22000Builds()
    {
        var report = UpdateHealthService.AssessSupport(19045, "22H2", "Pro", new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(SupportStatus.EndOfSupport, report.Status);
    }

    [Fact]
    public void Support_Windows10_21H2EndedIn2023NotIn2024()
    {
        // The table once carried 2024-06-13 for a version Microsoft retired on 2023-06-14, which told a
        // Windows 10 21H2 user their machine still received security updates for a year after it stopped.
        // The date is pinned to Microsoft's published lifecycle here so it cannot drift again.
        var beforeTheRealDate = UpdateHealthService.AssessSupport(19044, "21H2", "Pro", new DateTimeOffset(2023, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var afterTheRealDate = UpdateHealthService.AssessSupport(19044, "21H2", "Pro", new DateTimeOffset(2023, 6, 20, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(SupportStatus.Supported, beforeTheRealDate.Status);
        Assert.Equal(SupportStatus.EndOfSupport, afterTheRealDate.Status);
    }

    [Fact]
    public void Support_Windows10HasNoVersionsAfter22H2()
    {
        // A "23H2" entry once existed in the Windows 10 table with an invented end date. Windows 10 ended at
        // 22H2, so anything newer on this side of the split is not a Windows 10 machine and must fall to
        // Unknown rather than promise a date nobody published.
        var report = UpdateHealthService.AssessSupport(19045, "23H2", "Pro", new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(SupportStatus.Unknown, report.Status);
        Assert.False(UpdateHealthService.EndOfSupportWindows10.ContainsKey("23H2"));
    }

    [Fact]
    public void Support_Windows11_26H1EndsInMarch2028AsPublished()
    {
        // The table once carried an invented October 2028 date for this version. Microsoft's published end
        // date is 2028-03-15, so a machine on 26H1 must be reported past support in April 2028, not in
        // November.
        var before = UpdateHealthService.AssessSupport(27000, "26H1", "Pro", new DateTimeOffset(2028, 3, 1, 0, 0, 0, TimeSpan.Zero));
        var after = UpdateHealthService.AssessSupport(27000, "26H1", "Pro", new DateTimeOffset(2028, 3, 20, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(SupportStatus.Supported, before.Status);
        Assert.Equal(SupportStatus.EndOfSupport, after.Status);
    }

    [Fact]
    public void Support_Windows11_26H2IsInTheTable()
    {
        // 26H2 shipped days before this test was written. Without a row, a brand-new machine reads as
        // "unknown", which is honest but unhelpful when the lifecycle is published.
        var report = UpdateHealthService.AssessSupport(28000, "26H2", "Pro", new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(SupportStatus.Supported, report.Status);
        Assert.NotNull(report.EndOfSupport);
    }

    [Fact]
    public void Support_TreatsTheExtendedSecurityWindowAsEndOfServicing()
    {
        // Past end of support plus three years of paid extended updates, no programme covers it any more.
        var report = UpdateHealthService.AssessSupport(19045, "21H2", "Pro", new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(SupportStatus.EndOfServicing, report.Status);
    }

    [Fact]
    public void Support_EveryStatusHasAHumanLabel()
    {
        foreach (var status in Enum.GetValues<SupportStatus>())
        {
            var report = new SupportReport("1", "24H2", "Pro", status, null, null, "reason");
            Assert.False(string.IsNullOrWhiteSpace(report.StatusLabel), $"{status} has no label.");
        }
    }

    // --- Update health -----------------------------------------------------

    [Fact]
    public void UpdateHealth_TreatsAPendingRebootAsAProblem()
    {
        var report = new UpdateHealthReport(ServiceRunning: true, RebootPending: true, 0, 12, null, []);

        Assert.True(report.HasProblems);
        Assert.Contains("restart is pending", report.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UpdateHealth_ReportsACleanBillOfHealthWhenNothingIsWrong()
    {
        var report = new UpdateHealthReport(true, false, 0, 4, null, []);

        Assert.False(report.HasProblems);
    }

    [Fact]
    public void UpdateFailures_AreSummarisedAndCounted()
    {
        var json = """[{"Message":"Update failed: 0x80070002"},{"Message":"Update failed: 0x800f0922"}]""";

        var count = UpdateHealthService.ParseUpdateFailures(json, out var summaries);

        Assert.Equal(2, count);
        Assert.Equal(2, summaries.Count);
    }

    [Fact]
    public void UpdateFailures_MalformedOutputIsCountedAsZero()
    {
        Assert.Equal(0, UpdateHealthService.ParseUpdateFailures("nonsense", out var summaries));
        Assert.Empty(summaries);
    }

    // --- Contract registry isolation ---------------------------------------

    [Fact]
    public void RegistrationsInOneCatalogAreInvisibleToAnother()
    {
        // The reason the registries are instance state: with a single process-wide map, a preview registered
        // by one container satisfied the engine of another, and a destructive operation could be previewed by
        // an implementation that belonged to a different composition root entirely.
        var first = OperationCatalog.ForTesting([]);
        var second = OperationCatalog.ForTesting([]);

        first.Contracts.RegisterPreview("cleanup-safe", (_, _) => Task.FromResult(new OperationPreview([], [])));

        Assert.NotNull(first.Contracts.FindPreview("cleanup-safe"));
        Assert.Null(second.Contracts.FindPreview("cleanup-safe"));
    }

    [Fact]
    public void WithProOperationsCarriesTheSameRegistryForward()
    {
        var catalog = OperationCatalog.ForTesting([]);
        catalog.Contracts.RegisterPreview("custom-cleanup", (_, _) => Task.FromResult(new OperationPreview([], [])));

        var extended = catalog.WithProOperations([]);

        // If this returned a fresh registry, Pro entries would silently lose their previews and the engine
        // would begin refusing them.
        Assert.Same(catalog.Contracts, extended.Contracts);
        Assert.NotNull(extended.Contracts.FindPreview("custom-cleanup"));
    }

    [Fact]
    public void RegistryLookupIsCaseAndSeparatorInsensitiveLikeTheCatalog()
    {
        var catalog = OperationCatalog.ForTesting([]);
        catalog.Contracts.RegisterPreview("cleanup-safe", (_, _) => Task.FromResult(new OperationPreview([], [])));

        // The CLI accepts Full_Check and full-check interchangeably, so a registry keyed differently from the
        // catalog would resolve nothing at run time.
        Assert.NotNull(catalog.Contracts.FindPreview("CLEANUP_SAFE"));
        Assert.NotNull(catalog.Contracts.FindPreview("Cleanup Safe"));
    }

    [Fact]
    public void RegistryRejectsAnEmptyIdAndANullImplementation()
    {
        var registry = new ContractRegistry();

        Assert.Throws<ArgumentException>(() => registry.RegisterPreview("  ", (_, _) => Task.FromResult(new OperationPreview([], []))));
        Assert.Throws<ArgumentNullException>(() => registry.RegisterPreview("x", null!));
    }

    [Fact]
    public void EveryRegisteredPreviewCorrespondsToAnOperationInTheCatalog()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-registry-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);

            // A preview registered against an id that no operation has is dead code that looks like coverage.
            // The catalog is the only place that can know, so this is asserted here rather than trusted.
            foreach (var id in container.Contracts.RegisteredPreviewIds)
            {
                Assert.True(container.Catalog.TryGet(id, out _), $"Preview registered for unknown operation '{id}'.");
            }
            foreach (var id in container.Contracts.RegisteredVerificationIds)
            {
                Assert.True(container.Catalog.TryGet(id, out _), $"Verification registered for unknown operation '{id}'.");
            }
            Assert.NotEmpty(container.Contracts.RegisteredPreviewIds);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void CatalogResolvesTheRegisteredPreviewIntoTheContract()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-resolve-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);

            // "cleanup-safe" is Safe, so the contract has no preview attached to the entry itself; the only way
            // this can be true is if the registry was consulted.
            var contract = container.Catalog.ContractFor("cleanup-safe");

            Assert.NotNull(contract);
            Assert.NotNull(contract!.Preview);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    // --- Preconditions -----------------------------------------------------

    [Fact]
    public void CatalogResolvesRegisteredPreconditionsIntoTheContract()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-pre-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var contract = container.Catalog.ContractFor("docker-prune");

            // The engine has always implemented a precondition gate; before this, no operation declared one, so
            // the gate was reachable and never used. The unsafe operations are the ones that must have it.
            Assert.NotNull(contract);
            Assert.NotEmpty(contract!.Preconditions);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    [Theory]
    [InlineData("cleanup-deep")]
    [InlineData("repair-printer")]
    [InlineData("repair-windows-update")]
    [InlineData("reset-network")]
    [InlineData("docker-prune")]
    public void EveryDestructiveOrCriticalOperationDeclaresAtLeastOnePrecondition(string id)
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-pre2-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            var contract = container.Catalog.ContractFor(id);

            Assert.NotNull(contract);
            Assert.True(contract!.Risk >= OperationRisk.Destructive, $"{id} should be destructive or critical.");
            Assert.NotEmpty(contract.Preconditions);
            // A precondition with no reason to report is a check that cannot explain a refusal.
            Assert.All(contract.Preconditions, p => Assert.False(string.IsNullOrWhiteSpace(p.Description)));
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void EveryRegisteredPreconditionCorrespondsToAnOperationInTheCatalog()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-pre3-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);

            foreach (var id in container.Contracts.RegisteredPreconditionIds)
                Assert.True(container.Catalog.TryGet(id, out _), $"Precondition registered for unknown operation '{id}'.");

            Assert.NotEmpty(container.Contracts.RegisteredPreconditionIds);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void RegisteringTheSamePreconditionTwiceDoesNotDuplicateIt()
    {
        var registry = new ContractRegistry();
        var condition = new OperationPrecondition("is present", () => PreconditionResult.Ok());

        registry.RegisterPrecondition("x", condition);
        registry.RegisterPrecondition("x", condition);

        // A duplicate probe costs a duplicate system query and reports the same failure twice.
        Assert.Single(registry.FindPreconditions("x"));
    }

    [Fact]
    public void DeclaredPreconditionsComeBeforeRegisteredOnes()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-pre4-{Guid.NewGuid():N}");
        try
        {
            var container = ServiceContainer.Create(root);
            container.Contracts.RegisterPrecondition("reset-network",
                new OperationPrecondition("zzz registered last", () => PreconditionResult.Ok()));
            var operation = OperationById(container.Catalog, "reset-network");
            var withDeclared = operation with
            {
                Preconditions = [new OperationPrecondition("aaa declared first", () => PreconditionResult.Ok())]
            };

            var contract = container.Catalog.ResolveContract(withDeclared);

            Assert.Equal("aaa declared first", contract.Preconditions[0].Description);
            Assert.Equal("zzz registered last", contract.Preconditions[^1].Description);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    private static CatalogOperation OperationById(OperationCatalog catalog, string id)
    {
        Assert.True(catalog.TryGet(id, out var operation), $"'{id}' is not in the catalog.");
        return operation;
    }

    // --- Bounded enumeration ----------------------------------------------

    [Fact]
    public void ABoundedWalkStopsAtItsCeilingAndSaysSo()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-walk-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            for (var i = 0; i < 12; i++) File.WriteAllText(Path.Combine(root, $"f{i}.tmp"), "x");

            FileSafety.ResetLimit();
            var capped = FileSafety.EnumerateFilesSafe(root, maxEntries: 5).ToList();

            // The point of the ceiling is responsiveness, but a truncated count presented as a total is an
            // overstatement. The caller has to be able to detect that it stopped early.
            Assert.Equal(5, capped.Count);
            Assert.True(FileSafety.LimitReached);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void AnUnboundedWalkCompletesAndDoesNotClaimTruncation()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-walk2-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            for (var i = 0; i < 12; i++) File.WriteAllText(Path.Combine(root, $"f{i}.tmp"), "x");

            FileSafety.ResetLimit();
            var all = FileSafety.EnumerateFilesSafe(root).ToList();

            Assert.Equal(12, all.Count);
            Assert.False(FileSafety.LimitReached);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void AWalkUnderItsCeilingDoesNotClaimTruncation()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-walk3-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            for (var i = 0; i < 3; i++) File.WriteAllText(Path.Combine(root, $"f{i}.tmp"), "x");

            FileSafety.ResetLimit();
            _ = FileSafety.EnumerateFilesSafe(root, maxEntries: 50).ToList();

            Assert.False(FileSafety.LimitReached);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void ANegativeWalkCeilingIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FileSafety.EnumerateFilesSafe(Path.GetTempPath(), maxEntries: -1).ToList());
    }

    [Fact]
    public void APreviewCapIsBounded()
    {
        // A cap that is effectively unlimited is the same as no cap, and would be found only by running one.
        Assert.InRange(PreviewService.MaxMeasuredFiles, 1_000, 10_000_000);
    }

    [Fact]
    public void ProbesReportFailureRatherThanThrowingOnAnUnusablePath()
    {
        // The engine treats a thrown precondition as unmet, so a probe that throws would be reported as "not
        // satisfied" without a reason. These return a definite answer instead.
        Assert.False(Probes.DirectoryExists(""));
        Assert.False(Probes.DirectoryExists("   "));
        Assert.False(Probes.PathExists(""));
        Assert.False(Probes.ServiceExists(""));
    }

    [Fact]
    public void ProbesConfirmTheRealWindowsSystemDirectoryExists()
    {
        // A sanity check on the probe itself: if this failed, every system-directory precondition would be
        // refusing work for the wrong reason and the tests above would pass vacuously.
        Assert.True(Probes.DirectoryExists(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
    }
}
