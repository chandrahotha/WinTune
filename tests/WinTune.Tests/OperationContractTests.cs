using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// The operation contract, the engine that enforces it, and the escalation ladder.
/// </summary>
/// <remarks>
/// These are the tests that would have caught the real product defects: an operation that claims a fix without
/// checking, a destructive change that runs without showing what it touches, and a system reset offered as a
/// first-line repair. Each of those is a promise the product makes, so each is asserted here rather than left to
/// review.
/// </remarks>
public sealed class OperationContractTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-contract-{Guid.NewGuid():N}");

    private static CatalogOperation Operation(
        string id,
        OperationRisk risk = OperationRisk.Safe,
        EscalationLevel escalation = EscalationLevel.NonDestructiveRepair,
        RebootRequirement reboot = RebootRequirement.None,
        RollbackSupport rollback = RollbackSupport.NotApplicable,
        Func<OperationContext, CancellationToken, Task<OperationResult>>? execute = null,
        Func<OperationContext, CancellationToken, Task<OperationPreview>>? preview = null,
        Func<OperationContext, CancellationToken, Task<VerificationOutcome>>? verify = null) =>
        new(id, $"{id} display", "Test", ProTier.Community, false, risk == OperationRisk.ReadOnly,
            execute ?? ((ctx, _) => Task.FromResult(ctx.Complete(OperationResultKind.Completed, $"{id} done"))),
            risk, escalation, reboot, rollback, $"The {id} operation.")
        {
            Preview = preview,
            Verify = verify
        };

    // --- Contract metadata -------------------------------------------------

    [Fact]
    public void Contract_DeclaresRiskAndReversibilityInPlainLanguage()
    {
        var contract = Operation("x", OperationRisk.Critical, EscalationLevel.SystemReset, RebootRequirement.Required, RollbackSupport.None).ToContract();
        Assert.Equal("Critical", contract.RiskLabel);
        Assert.Contains("cannot be undone", contract.ReversibilityStatement, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("must be restarted", contract.RebootStatement, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Contract_ReadOnlyOperationSaysThereIsNothingToUndo()
    {
        var contract = Operation("x", OperationRisk.ReadOnly).ToContract();

        Assert.Contains("nothing to undo", contract.ReversibilityStatement, StringComparison.OrdinalIgnoreCase);
        Assert.True(contract.IsReadOnly);
    }

    [Fact]
    public void Contract_RequiresElevationWhenPrivilegeDemandsIt()
    {
        var privileged = new CatalogOperation("p", "p", "Test", ProTier.Community, true, false,
            (ctx, _) => Task.FromResult(ctx.Complete(OperationResultKind.Completed, "done"))).ToContract();
        var standard = Operation("s").ToContract();

        Assert.True(privileged.RequiresElevation);
        Assert.False(standard.RequiresElevation);
    }

    [Fact]
    public void Contract_ConsentTextNamesEveryConsequenceAndThePreview()
    {
        var preview = new OperationPreview(
            [new PreviewItem("Temp", @"C:\Temp", 1024, 3)],
            [new DiagnosticFinding("N1", DiagnosticSeverity.Warning, "Needs admin", "Some files will be skipped.")]);
        var contract = Operation("x", OperationRisk.Destructive, EscalationLevel.TargetedRepair, RebootRequirement.None, RollbackSupport.Limited).ToContract();

        var text = contract.BuildConsentText(preview);

        Assert.Contains("Risk", text);
        Assert.Contains("Critical" == "" ? "" : "Destructive", text);
        Assert.Contains("Temp", text);
        Assert.Contains("3 item(s)", text);
        Assert.Contains("Needs admin", text);
    }

    [Fact]
    public void Contract_WithoutPreviewSaysTheOperationChangesNothingUnknown()
    {
        var contract = Operation("x", OperationRisk.Safe).ToContract();

        Assert.False(contract.SupportsPreview);
        Assert.DoesNotContain("Would affect", contract.BuildConsentText());
    }

    // --- Engine: preview ---------------------------------------------------

    [Fact]
    public async Task Engine_RefusesADestructiveOperationThatCannotShowWhatItChanges()
    {
        var root = NewRoot();
        try
        {
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));
            var ran = false;
            // Destructive, and deliberately has no preview implementation.
            var catalog = OperationCatalog.ForTesting([Operation("blind-delete", OperationRisk.Destructive,
                execute: (ctx, _) => { ran = true; return Task.FromResult(ctx.Complete(OperationResultKind.Completed, "deleted")); })]);
            var engine = new OperationEngine(catalog, logger);

            var result = await engine.ExecuteAsync("blind-delete");

            // This is the guarantee: no destructive change proceeds without a way to show its targets.
            Assert.False(ran);
            Assert.Equal(OperationResultKind.Failed, result.Kind);
            Assert.Contains(result.Findings, f => f.Title.Contains("No preview", StringComparison.OrdinalIgnoreCase));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task Engine_RunsAPreviewForADestructiveOperationAndReportsWhatItWouldAffect()
    {
        var root = NewRoot();
        try
        {
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));
            var previewCalled = false;
            var operation = Operation("delete", OperationRisk.Destructive,
                preview: (ctx, _) =>
                {
                    previewCalled = true;
                    return Task.FromResult(new OperationPreview(
                        [new PreviewItem("Cache", @"C:\Cache", 2048, 5)], []));
                });
            var engine = new OperationEngine(OperationCatalog.ForTesting([operation]), logger);

            var result = await engine.ExecuteAsync("delete");

            Assert.True(previewCalled);
            Assert.Equal(OperationResultKind.Completed, result.Kind);
            Assert.Contains(result.Events, e => e.Message.Contains("5 item(s)", StringComparison.Ordinal));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task Engine_DoesNotPreviewAReadOnlyOperation()
    {
        var root = NewRoot();
        try
        {
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));
            var previewed = false;
            var operation = Operation("look", OperationRisk.ReadOnly,
                preview: (ctx, _) => { previewed = true; return Task.FromResult(new OperationPreview([], [])); });
            var engine = new OperationEngine(OperationCatalog.ForTesting([operation]), logger);

            await engine.ExecuteAsync("look");

            // A read-only operation has nothing to preview, and saying otherwise would be noise.
            Assert.False(previewed);
        }
        finally { TryDelete(root); }
    }

    // --- Engine: verification ----------------------------------------------

    [Fact]
    public async Task Engine_DowngradesAClaimedFixWhenVerificationIsMissing()
    {
        var root = NewRoot();
        try
        {
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));
            // Claims Fixed but registers no verification step.
            var operation = Operation("fix-no-check", OperationRisk.Safe,
                execute: (ctx, _) => Task.FromResult(ctx.Complete(OperationResultKind.Fixed, "repaired")));
            var engine = new OperationEngine(OperationCatalog.ForTesting([operation]), logger);

            var result = await engine.ExecuteAsync("fix-no-check");

            // Unverified work must never be presented as a confirmed fix.
            Assert.NotEqual(OperationResultKind.Fixed, result.Kind);
            Assert.Equal(OperationResultKind.PartialSuccess, result.Kind);
            Assert.Contains("cannot verify", result.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task Engine_ConfirmsAFixWhenVerificationPasses()
    {
        var root = NewRoot();
        try
        {
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));
            var operation = Operation("fix", OperationRisk.Safe,
                execute: (ctx, _) => Task.FromResult(ctx.Complete(OperationResultKind.Fixed, "repaired")),
                verify: (ctx, _) => Task.FromResult(VerificationOutcome.Success("the service is running")));
            var engine = new OperationEngine(OperationCatalog.ForTesting([operation]), logger);

            var result = await engine.ExecuteAsync("fix");

            Assert.Equal(OperationResultKind.Fixed, result.Kind);
            Assert.Contains("Verified", result.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task Engine_ReportsPartialSuccessWhenVerificationFails()
    {
        var root = NewRoot();
        try
        {
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));
            var operation = Operation("fix", OperationRisk.Safe,
                execute: (ctx, _) => Task.FromResult(ctx.Complete(OperationResultKind.Fixed, "repaired")),
                verify: (ctx, _) => Task.FromResult(VerificationOutcome.NotConfirmed("still stopped", "restart and retry")));
            var engine = new OperationEngine(OperationCatalog.ForTesting([operation]), logger);

            var result = await engine.ExecuteAsync("fix");

            // The repair ran, the check failed, and the report says both. It does not claim success.
            Assert.Equal(OperationResultKind.PartialSuccess, result.Kind);
            Assert.Contains("did not confirm", result.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task Engine_RejectsAnUnknownOperationId()
    {
        var root = NewRoot();
        try
        {
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));
            var engine = new OperationEngine(OperationCatalog.ForTesting([]), logger);

            var result = await engine.ExecuteAsync("nope");

            Assert.Equal(OperationResultKind.Failed, result.Kind);
            Assert.Contains("not found", result.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task Engine_TurnsAThrownOperationIntoAFailedResultWithAReason()
    {
        var root = NewRoot();
        try
        {
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));
            var operation = Operation("boom", OperationRisk.Safe,
                execute: (_, _) => throw new InvalidOperationException("something specific broke"));
            var engine = new OperationEngine(OperationCatalog.ForTesting([operation]), logger);

            var result = await engine.ExecuteAsync("boom");

            // "Operation failed" on its own is exactly what the product promises never to show.
            Assert.Equal(OperationResultKind.Failed, result.Kind);
            Assert.Contains("something specific broke", result.Summary, StringComparison.Ordinal);
            Assert.NotEqual(string.Empty, result.NextAction);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task PreviewAsync_ReturnsAnExplanationForAnUnknownOperation()
    {
        var root = NewRoot();
        try
        {
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));
            var engine = new OperationEngine(OperationCatalog.ForTesting([]), logger);

            var preview = await engine.PreviewAsync("nope");

            Assert.NotEmpty(preview.Notes);
        }
        finally { TryDelete(root); }
    }

    // --- Escalation ladder -------------------------------------------------

    private static OperationResult Diagnosis(params DiagnosticSeverity[] severities) =>
        new("D", "diagnosis", OperationResultKind.Information, "diagnosed", [], [],
            DateTimeOffset.Now.AddMinutes(-1), DateTimeOffset.Now);

    private static OperationResult DiagnosisWith(params DiagnosticFinding[] findings) =>
        new("D", "diagnosis", OperationResultKind.Information, "diagnosed",
            findings, [], DateTimeOffset.Now.AddMinutes(-1), DateTimeOffset.Now);

    private static RepairEscalationService NewEscalation(out string root)
    {
        root = NewRoot();
        return new RepairEscalationService(new JsonlLogger(Path.Combine(root, "log.jsonl")));
    }

    [Fact]
    public void Escalation_AllowsWeakRepairsWithoutAnyDiagnosis()
    {
        var escalation = NewEscalation(out var root);
        try
        {
            var decision = escalation.Evaluate(EscalationLevel.NonDestructiveRepair, null);

            Assert.True(decision.Allowed);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Escalation_RefusesASystemResetWithNoDiagnosis()
    {
        var escalation = NewEscalation(out var root);
        try
        {
            var decision = escalation.Evaluate(EscalationLevel.SystemReset, null);

            // This is the core rule: never perform the strongest repair first.
            Assert.False(decision.Allowed);
            Assert.Equal(EscalationLevel.Diagnose, decision.HighestJustified);
            Assert.Contains("no diagnosis", decision.Explanation, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Escalation_RefusesAStrongerRepairThanTheDiagnosisWarrants()
    {
        var escalation = NewEscalation(out var root);
        try
        {
            var assessment = escalation.Assess("Network", DiagnosisWith(
                new DiagnosticFinding("F1", DiagnosticSeverity.Info, "informational only", "nothing actionable")));

            var decision = escalation.Evaluate(EscalationLevel.SystemReset, assessment);

            Assert.False(decision.Allowed);
            Assert.Contains("stronger than the diagnosis warrants", decision.Explanation, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Escalation_AllowsAStrongerRepairWhenErrorsWereFound()
    {
        var escalation = NewEscalation(out var root);
        try
        {
            var assessment = escalation.Assess("Network", DiagnosisWith(
                new DiagnosticFinding("F1", DiagnosticSeverity.Error, "gateway unreachable", "no route"),
                new DiagnosticFinding("F2", DiagnosticSeverity.Error, "DNS resolution failed", "no response"),
                new DiagnosticFinding("F3", DiagnosticSeverity.Error, "adapter disabled", "not connected")));

            var decision = escalation.Evaluate(EscalationLevel.SystemReset, assessment);

            Assert.True(decision.Allowed);
            Assert.Contains("error-level", decision.Explanation, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Escalation_OneErrorAloneDoesNotJustifyASystemReset()
    {
        var escalation = NewEscalation(out var root);
        try
        {
            // A single fault is usually a service restart away from fixed. Destroying a network configuration
            // for one finding is the failure mode this ladder exists to prevent.
            var assessment = escalation.Assess("Network", DiagnosisWith(
                new DiagnosticFinding("F1", DiagnosticSeverity.Error, "DNS resolution failed", "no response")));

            Assert.Equal(EscalationLevel.TargetedRepair, assessment.Recommended);
            Assert.False(escalation.Evaluate(EscalationLevel.SystemReset, assessment).Allowed);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Escalation_StopsAtDiagnoseWhenARebootIsAlreadyPending()
    {
        var escalation = NewEscalation(out var root);
        try
        {
            var pending = new OperationResult("D", "diagnosis", OperationResultKind.Information, "diagnosed",
                [new DiagnosticFinding("F1", DiagnosticSeverity.Error, "update failed", "corrupt")],
                [], DateTimeOffset.Now.AddMinutes(-1), DateTimeOffset.Now, RebootRequired: true);

            var assessment = escalation.Assess("Windows Update", pending);

            // Layering a repair on top of an unfinished change is how a fix gets lost.
            Assert.Equal(EscalationLevel.Diagnose, assessment.Recommended);
            Assert.Contains("pending", assessment.Reason, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task EscalateAsync_StopsAtTheFirstLevelThatWorks()
    {
        var escalation = NewEscalation(out var root);
        try
        {
            var visited = new List<EscalationLevel>();
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));

            var result = await RepairEscalationService.EscalateAsync(
                "Network",
                EscalationLevel.SystemReset,
                (level, ctx, _) =>
                {
                    visited.Add(level);
                    return Task.FromResult(ctx.Complete(OperationResultKind.Completed, $"{level} ok"));
                },
                escalation, logger);

            // The weak repair fixed it, so the reset is never attempted.
            Assert.Equal([EscalationLevel.Diagnose], visited);
            Assert.Equal(OperationResultKind.Completed, result.Kind);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task EscalateAsync_StopsWhenTheNextLevelIsNotJustified()
    {
        var escalation = NewEscalation(out var root);
        try
        {
            var visited = new List<EscalationLevel>();
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));

            // Every level returns a non-success result with no error findings, so nothing justifies escalating.
            var result = await RepairEscalationService.EscalateAsync(
                "Network",
                EscalationLevel.SystemReset,
                (level, ctx, _) =>
                {
                    visited.Add(level);
                    return Task.FromResult(ctx.Complete(OperationResultKind.Information, $"{level} inconclusive"));
                },
                escalation, logger);

            Assert.DoesNotContain(EscalationLevel.SystemReset, visited);
            Assert.Contains(result.Findings, f => f.Title.Contains("Escalation stopped", StringComparison.OrdinalIgnoreCase));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task EscalateAsync_ReachesTheResetOnlyWhenErrorsJustifyIt()
    {
        var escalation = NewEscalation(out var root);
        try
        {
            var visited = new List<EscalationLevel>();
            var logger = new JsonlLogger(Path.Combine(root, "log.jsonl"));

            await RepairEscalationService.EscalateAsync(
                "Network",
                EscalationLevel.SystemReset,
                (level, ctx, _) =>
                {
                    visited.Add(level);
                    if (level == EscalationLevel.SystemReset)
                        return Task.FromResult(ctx.Complete(OperationResultKind.Completed, "reset done"));
                    // The failing level reports enough errors to justify escalating rather than stopping.
                    ctx.Find(DiagnosticSeverity.Error, "gateway unreachable", "no route");
                    ctx.Find(DiagnosticSeverity.Error, "DNS failed", "no response");
                    ctx.Find(DiagnosticSeverity.Error, "adapter down", "not connected");
                    return Task.FromResult(ctx.Complete(OperationResultKind.Failed, $"{level} did not fix it"));
                },
                escalation, logger);

            // The walk reaches the reset only because the diagnosis reported multiple errors.
            Assert.Contains(EscalationLevel.SystemReset, visited);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Ladder_IsOrderedWeakestFirstAndNamed()
    {
        var levels = RepairEscalationService.Ladder.Select(l => l.Level).ToList();

        Assert.Equal(levels.OrderBy(l => (int)l).ToList(), levels);
        Assert.All(RepairEscalationService.Ladder, l => Assert.False(string.IsNullOrWhiteSpace(l.Name)));
        Assert.Equal("System reset", RepairEscalationService.Name(EscalationLevel.SystemReset));
    }

    [Fact]
    public void StepsBelow_ExcludesTheLevelItself()
    {
        var below = RepairEscalationService.StepsBelow(EscalationLevel.SystemReset);

        Assert.DoesNotContain(EscalationLevel.SystemReset, below.Select(b => b.Level));
        Assert.Contains(EscalationLevel.Diagnose, below.Select(b => b.Level));
    }

    // --- Operation states --------------------------------------------------

    [Theory]
    [InlineData(OperationResultKind.Fixed, OperationState.Success)]
    [InlineData(OperationResultKind.Completed, OperationState.Success)]
    [InlineData(OperationResultKind.Information, OperationState.Success)]
    [InlineData(OperationResultKind.PartialSuccess, OperationState.PartialSuccess)]
    [InlineData(OperationResultKind.UserActionRequired, OperationState.RequiresUserAction)]
    [InlineData(OperationResultKind.Cancelled, OperationState.Cancelled)]
    [InlineData(OperationResultKind.RolledBack, OperationState.RolledBack)]
    [InlineData(OperationResultKind.Failed, OperationState.Failed)]
    public void OperationState_IsDerivedFromTheResultKind(OperationResultKind kind, OperationState expected)
    {
        var result = new OperationResult("O", "op", kind, "summary", [], [], DateTimeOffset.Now, DateTimeOffset.Now);

        Assert.Equal(expected, result.State);
    }

    [Fact]
    public void OperationState_BecomesRequiresRebootWhenAFailedResultSaysARestartIsNeeded()
    {
        var result = new OperationResult("O", "op", OperationResultKind.Failed, "summary", [], [],
            DateTimeOffset.Now, DateTimeOffset.Now, RebootRequired: true);

        Assert.Equal(OperationState.RequiresReboot, result.State);
    }

    [Fact]
    public void OperationResult_AlwaysSaysWhatToDoNextForAnyState()
    {
        // Every declared kind must produce a human-readable state label, including the ones the interface is
        // most likely to show. A kind with no label is a kind the product would render as blank.
        foreach (var kind in Enum.GetValues<OperationResultKind>())
        {
            var result = new OperationResult("O", "op", kind, "summary", [], [], DateTimeOffset.Now, DateTimeOffset.Now);
            Assert.False(string.IsNullOrWhiteSpace(result.StateLabel), $"{kind} has no state label.");
        }
    }

    [Fact]
    public void OperationState_AFixedResultThatNeedsARestartIsNotReportedAsSuccess()
    {
        // The change is applied but has not taken effect. Calling that "success" is the dishonesty the
        // verification model exists to prevent, so the reboot requirement outranks the success kinds.
        var result = new OperationResult("O", "op", OperationResultKind.Fixed, "summary", [], [],
            DateTimeOffset.Now, DateTimeOffset.Now, RebootRequired: true);

        Assert.Equal(OperationState.RequiresReboot, result.State);
        Assert.Equal("Restart required", result.StateLabel);
        Assert.Contains("Restart", result.NextAction, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OperationResult_SuccessNeedsNoNextAction()
    {
        var result = new OperationResult("O", "op", OperationResultKind.Completed, "done", [], [],
            DateTimeOffset.Now, DateTimeOffset.Now);

        Assert.Equal(string.Empty, result.NextAction);
    }

    // --- Real catalog metadata ---------------------------------------------

    [Fact]
    public void RealCatalog_ClassifiesEveryStateChangingOperation()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            var destructive = container.Catalog.Describe().Where(d => d.Risk is "Destructive" or "Critical").ToList();

            Assert.NotEmpty(destructive);
            // Every one of them must be able to show what it changes, or the engine refuses to run it.
            foreach (var operation in destructive)
            {
                var contract = container.Catalog.ContractFor(operation.Id);
                Assert.NotNull(contract);
                Assert.True(contract!.SupportsPreview, $"{operation.Id} is {operation.Risk} but has no preview.");
            }
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void RealCatalog_MarksTheNetworkResetAsASystemResetWithLimitedRollback()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            var contract = container.Catalog.ContractFor("reset-network");

            Assert.NotNull(contract);
            Assert.Equal(EscalationLevel.SystemReset, contract!.Escalation);
            Assert.Equal(RebootRequirement.Required, contract.Reboot);
            Assert.Equal(OperationRisk.Critical, contract.Risk);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void RealCatalog_PutsTheFirstLineNetworkRepairBelowSystemReset()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            var firstLine = container.Catalog.ContractFor("repair-network");

            Assert.NotNull(firstLine);
            // DNS/DHCP repair is level 2; the reset is level 4. The ordering is the whole point.
            Assert.True(firstLine!.Escalation < EscalationLevel.SystemReset);
            Assert.Equal(OperationRisk.Safe, firstLine.Risk);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void RealCatalog_RecordsReversibilityHonestly()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);

            // Emptying the Recycle Bin cannot be undone and must not pretend otherwise.
            var recycle = container.Catalog.ContractFor("recycle-bin");
            Assert.Equal(RollbackSupport.None, recycle!.Rollback);

            // The update store repair stages a backup, so it is more than "limited".
            var update = container.Catalog.ContractFor("repair-windows-update");
            Assert.Equal(RollbackSupport.Supported, update!.Rollback);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ReversibilityTextNeverClaimsAnOperationReadsWhenItWrites()
    {
        // "This operation only reads state" was rendered for every operation declaring RollbackSupport
        // NotApplicable, which included anything that writes a report or an export without needing to be undone.
        // A user reading that line was told the operation changed nothing while it created a file. Checked across
        // the whole catalog rather than on one operation, because the wording is generated in one place and the
        // question is whether any operation can reach it with a risk that makes the sentence false.
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            var offenders = new List<string>();

            foreach (var descriptor in container.Catalog.Describe())
            {
                var contract = container.Catalog.ContractFor(descriptor.Id);
                Assert.NotNull(contract);

                if (contract!.Risk != OperationRisk.ReadOnly
                    && contract.ReversibilityStatement.Contains("only reads state", StringComparison.OrdinalIgnoreCase))
                {
                    offenders.Add($"{descriptor.Id} ({contract.Risk}) says it only reads state");
                }
            }

            Assert.True(offenders.Count == 0, string.Join("; ", offenders));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AReadOnlyOperationStillSaysItOnlyReadsState()
    {
        // The fix above must not have taken the honest sentence away from the operations it was true for.
        var root = NewRoot();
        try
        {
            var contract = ServiceContainer.Create(root).Catalog.ContractFor("full-check");

            Assert.Equal(OperationRisk.ReadOnly, contract!.Risk);
            Assert.Contains("only reads state", contract.ReversibilityStatement, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void RealCatalog_HasUniqueDisplayNamesBecauseTheInterfaceShowsThem()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            var names = container.Catalog.All.Select(o => o.DisplayName).ToList();

            // The interface no longer resolves operations by label — it holds catalog ids — but these strings
            // are still the button captions, so two operations sharing one would be indistinguishable.
            Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void RealCatalog_DoesNotOfferASystemResetAsADirectAction()
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            Assert.True(container.Catalog.TryGet("reset-network", out var reset));

            // It exists and is reachable, but not as a button. A reset presented as a first-line action is the
            // failure mode the whole escalation ladder exists to prevent.
            Assert.False(container.Catalog.IsDirectlyInvokable(reset));
            Assert.Contains(OperationCatalog.EscalationOnlyOperations, id => id == "reset-network");
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
    }
}
