using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// Executes an <see cref="OperationContract"/> with its preconditions, preview and verification in order.
/// </summary>
/// <remarks>
/// Every state-changing operation in the product runs through here, from the cockpit and from the CLI alike.
/// That is deliberate: the guarantees the product makes — a preview before a destructive change, preconditions
/// checked before execution, verification before any claim of success — are properties of the engine, not of
/// each individual service. A service that forgot to be careful would otherwise be a hole straight through
/// the product's central promise.
/// <para>
/// The engine refuses work rather than performing it unsafely: a destructive operation with no preview
/// implementation cannot run, and a result claiming a fix without a verification step is downgraded rather
/// than reported as verified.
/// </para>
/// </remarks>
public sealed class OperationEngine
{
    private readonly OperationCatalog _catalog;
    private readonly JsonlLogger _logger;

    // Optional, so the engine can be constructed in a test without one. When present, both the governance list
    // and the second-approval policy are enforced here rather than by each caller.
    private readonly ExecutionApprovalService? _approvals;
    private readonly OperationGovernanceService? _governance;

    public OperationEngine(
        OperationCatalog catalog,
        JsonlLogger logger,
        ExecutionApprovalService? approvals = null,
        OperationGovernanceService? governance = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(logger);
        _catalog = catalog;
        _logger = logger;
        _approvals = approvals;
        _governance = governance;
    }

    /// <summary>
    /// Refuses an operation this machine's governance list excludes or restricts.
    /// </summary>
    /// <remarks>
    /// Exclusion wins over everything else here, including a valid approval. A list that an approval can override
    /// is an advisory note rather than a control. The approved-only restriction is enforced here too, so it
    /// governs every entry point — cockpit, CLI, runbook or schedule — rather than only the template validation
    /// that happened to consult it before.
    /// </remarks>
    private OperationResult? CheckGovernance(OperationContract contract, OperationContext ctx)
    {
        if (_governance is null) return null;

        var policy = _governance.Current;

        if (policy.IsExcluded(contract.Id))
        {
            ctx.Find(DiagnosticSeverity.Error, $"Prohibited by governance: {contract.DisplayName}",
                $"{contract.Id} appears in this machine's exclusion list.",
                "Remove it from the exclusion list if that is wrong. An approval does not override an exclusion.");
            return ctx.Complete(OperationResultKind.UserActionRequired,
                $"{contract.DisplayName} is excluded by this machine's governance list.");
        }

        if (policy.RestrictToApproved && !policy.IsApproved(contract.Id))
        {
            ctx.Find(DiagnosticSeverity.Error, $"Not on the approved list: {contract.DisplayName}",
                $"{contract.Id} is not on this machine's approved operations list, and governance restricts use to approved operations.",
                "Add it to the approved list if it is intended to run here.");
            return ctx.Complete(OperationResultKind.UserActionRequired,
                $"{contract.DisplayName} is not on this machine's approved operations list.");
        }

        return null;
    }

    /// <summary>
    /// The full contract for one operation, including anything attached directly or registered in the catalog's
    /// registry.
    /// </summary>
    /// <remarks>
    /// This is the single place preview and verification are resolved from, so the engine, the interface and
    /// any test asking "what would this operation do?" all see the same answer. A contract that omitted the
    /// registered preview would make a destructive operation look unpreviewable to everything except the
    /// engine, which is exactly the kind of disagreement that hides a hole.
    /// </remarks>
    public OperationContract ResolveContract(CatalogOperation operation) => _catalog.ResolveContract(operation);

    /// <summary>Runs one operation by catalog id with the full contract applied.</summary>
    public async Task<OperationResult> ExecuteAsync(string operationId, CancellationToken ct = default)
    {
        if (!_catalog.TryGet(operationId, out var operation))
        {
            return Rejection($"no WinTune operation is registered as '{operationId}'.");
        }
        return await ExecuteAsync(operation, ct);
    }

    /// <summary>Runs one operation with the full contract applied.</summary>
    public Task<OperationResult> ExecuteAsync(CatalogOperation operation, CancellationToken ct = default) =>
        ExecuteAsync(operation, approvedPreview: null, ct);

    /// <summary>
    /// Runs one operation against a preview the caller has already enumerated and shown the user.
    /// </summary>
    /// <param name="operation">The catalog entry to run.</param>
    /// <param name="approvedPreview">
    /// The preview the user actually saw and approved, or null to enumerate one here. The interface passes the
    /// preview it displayed rather than having the engine enumerate a second time, because consent given for a
    /// set of paths should attach to that set: a re-enumeration can return a different list, and approving
    /// "delete these 40 files" then deleting a different 40 is not consent.
    /// </param>
    /// <param name="ct">Cancellation.</param>
    public async Task<OperationResult> ExecuteAsync(
        CatalogOperation operation,
        OperationPreview? approvedPreview,
        CancellationToken ct = default,
        string? approvalGrantId = null)
    {
        var contract = ResolveContract(operation);
        var ctx = new OperationContext(contract.DisplayName, _logger, contract.Id);

        try
        {
            // --- Governance ---------------------------------------------------
            // Checked before preconditions and before any preview is enumerated.
            //
            // Ordering matters twice over. An excluded operation must be refused for the reason it is excluded,
            // rather than for whatever unrelated precondition happens to fail first. And enumerating a deep-cleanup
            // preview means walking a large part of the disk - half a minute of real work - to produce a preview
            // for something that was never going to run.
            var excluded = CheckGovernance(contract, ctx);
            if (excluded is not null) return excluded;

            // --- Preconditions ------------------------------------------------
            ctx.Step("Preconditions");
            var blocked = CheckPreconditions(contract, ctx);
            if (blocked is not null) return blocked;

            // --- Preview ------------------------------------------------------
            // Enumerated for every operation that changes something, not only on request. Showing the user what
            // is about to happen is the point; making it opt-in is how a preview gets skipped.
            OperationPreview? preview = approvedPreview;
            if (contract.Risk >= OperationRisk.Destructive && preview is null)
            {
                preview = contract.Preview is not null ? await contract.Preview(ctx, ct) : null;
            }

            if (contract.Risk >= OperationRisk.Destructive)
            {
                ctx.Step("Preview");
                if (preview is null)
                {
                    // Refused rather than silently performed. A destructive change with no way to show what it
                    // would touch is exactly the case the preview exists to prevent.
                    ctx.Find(DiagnosticSeverity.Error, "No preview available",
                        $"{contract.DisplayName} is classified as {contract.RiskLabel.ToLowerInvariant()} but does not implement a preview, so it will not run.",
                        "This is a product defect: every operation above Safe must be able to enumerate its targets.");
                    return ctx.Complete(OperationResultKind.Failed,
                        $"{contract.DisplayName} was refused because it cannot show what it would change.");
                }
                LogPreview(ctx, preview);
            }

            // --- Second approval ----------------------------------------------
            // Runs after the preview exists, because the approval is bound to a fingerprint of the preview that
            // was actually shown. Approving before enumerating would approve a name rather than a set of paths,
            // which is the thing ordinary preview consent already refuses to do.
            //
            // An operation with no preview is still governed. Leaving this block inside "preview is not null"
            // meant a policy that marked a preview-less operation SecondApproval or Prohibited silently did
            // nothing to it, which is a fail-open in the one path that is supposed to fail closed.
            if (_approvals is not null)
            {
                ctx.Step("Approval");
                // The fingerprint covers each item's category, path and size: the same three fields the user was shown. Two
                // previews of the same paths at different sizes are different consents. An operation with no preview
                // has a stable empty fingerprint, so its approval cannot be borrowed by a different target set.
                var fingerprint = ExecutionApprovalService.FingerprintPreview(
                    (preview?.Items ?? []).Select(i => $"{i.Category}|{i.Path}|{i.Bytes?.ToString() ?? "-"}"));
                var decision = _approvals.Authorise(contract.Id, fingerprint, approvalGrantId, DateTimeOffset.UtcNow);

                if (!decision.MayProceed)
                {
                    ctx.Find(DiagnosticSeverity.Error, $"Approval required: {decision.StateLabel}",
                        decision.Explanation, decision.NextAction);
                    return ctx.Complete(OperationResultKind.UserActionRequired,
                        $"{contract.DisplayName} was not approved: {decision.StateLabel}.");
                }

                if (decision.Verdict == ApprovalVerdict.Granted)
                {
                    ctx.Log(DiagnosticSeverity.Info, decision.Explanation);
                }
            }

            // --- Execution ----------------------------------------------------
            ctx.Step("Executing");
            var result = await contract.Execute(ctx, ct);

            // --- Verification -------------------------------------------------
            // A result that claims a fix is only reported as verified if something actually re-read the system.
            return contract.Risk == OperationRisk.ReadOnly
                ? result
                : await ApplyVerificationAsync(contract, result, ctx, ct);
        }
        catch (OperationCanceledException)
        {
            _logger.Info("Operation cancelled", new { operation = contract.Id });
            return ctx.Complete(OperationResultKind.Cancelled, $"{contract.DisplayName} was cancelled. No further changes were made.");
        }
        catch (Exception ex)
        {
            _logger.Error("Operation threw", ex, new { operation = contract.Id, risk = contract.Risk.ToString() });
            ctx.Find(DiagnosticSeverity.Error, $"{contract.DisplayName} failed",
                $"{ex.GetType().Name}: {ex.Message}",
                "Nothing beyond what the findings describe was changed. Start with the read-only diagnosis for this area.");
            return ctx.Complete(OperationResultKind.Failed, $"{contract.DisplayName} failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Produces a preview without running anything. Used by the interface's "what would this do" action and by
    /// <c>--dry-run</c>.
    /// </summary>
    public async Task<OperationPreview> PreviewAsync(string operationId, CancellationToken ct = default)
    {
        if (!_catalog.TryGet(operationId, out var operation))
            return new OperationPreview([], [new DiagnosticFinding("F-001", DiagnosticSeverity.Error, "Unknown operation", $"No WinTune operation is registered as '{operationId}'.")]);
        var preview = ResolveContract(operation).Preview;
        if (preview is null)
            return new OperationPreview([], [new DiagnosticFinding("F-001", DiagnosticSeverity.Warning, "No preview available", $"{operation.DisplayName} is read-only or does not enumerate its targets.")]);
        return await preview(new OperationContext(operation.DisplayName, _logger), ct);
    }

    /// <summary>Writes a preview into the operation log so the record shows what was approved.</summary>
    private static void LogPreview(OperationContext ctx, OperationPreview preview)
    {
        ctx.Log(DiagnosticSeverity.Info, preview.Summary);
        foreach (var item in preview.Items)
            ctx.Log(DiagnosticSeverity.Info, $"{item.Category}: {item.ItemCount:N0} item(s), {CleanupService.FormatBytes(item.Bytes ?? 0)} at {item.Path}");
        foreach (var note in preview.Notes)
            ctx.Log(note.Severity, $"{note.Title}: {note.Detail}");
    }

    private static OperationResult? CheckPreconditions(OperationContract contract, OperationContext ctx)
    {
        foreach (var precondition in contract.Preconditions)
        {
            PreconditionResult outcome;
            try
            {
                outcome = precondition.Check();
            }
            catch (Exception ex)
            {
                // A precondition that throws is treated as unmet. Guessing "satisfied" after a failed check is
                // how a safety gate gets bypassed.
                outcome = PreconditionResult.Fail($"the check could not be completed ({ex.GetType().Name})");
            }
            if (outcome.Satisfied) continue;
            ctx.Find(DiagnosticSeverity.Warning, "Precondition not met", $"{precondition.Description}: {outcome.Reason}");
            return ctx.Complete(OperationResultKind.UserActionRequired,
                $"{contract.DisplayName} did not run: {precondition.Description} — {outcome.Reason}");
        }
        return null;
    }

    private async Task<OperationResult> ApplyVerificationAsync(
        OperationContract contract,
        OperationResult result,
        OperationContext ctx,
        CancellationToken ct)
    {
        if (contract.Verify is null)
        {
            // No verification available: the result is kept but never dressed up as a confirmed fix.
            if (result.Kind == OperationResultKind.Fixed)
            {
                ctx.Log(DiagnosticSeverity.Warning,
                    $"{contract.DisplayName} reported a fix, but this operation has no verification step, so the result is recorded as unconfirmed.");
                return ctx.Complete(OperationResultKind.PartialSuccess,
                    $"{contract.DisplayName} finished, but WinTune cannot verify the change independently. {result.Summary}",
                    result.ReclaimedBytes);
            }
            return result;
        }

        ctx.Step("Verifying");
        var verification = await contract.Verify(ctx, ct);
        if (verification.Confirmed)
        {
            ctx.Log(DiagnosticSeverity.Success, $"Verified: {verification.Observed}");
            return ctx.Complete(result.Kind == OperationResultKind.Failed ? OperationResultKind.Completed : result.Kind,
                $"{result.Summary} Verified: {verification.Observed}",
                result.ReclaimedBytes, result.RebootRequired);
        }

        ctx.Find(DiagnosticSeverity.Error, "Verification did not confirm the change",
            verification.Observed,
            verification.RecommendedAction ?? "Re-run the diagnosis for this area to see the current state.");
        return ctx.Complete(OperationResultKind.PartialSuccess,
            $"{contract.DisplayName} ran, but verification did not confirm the result. {verification.Observed}",
            result.ReclaimedBytes, result.RebootRequired);
    }

    private static OperationResult Rejection(string reason) =>
        new($"OP-{DateTime.Now:yyyyMMdd-HHmmss}", "Operation lookup", OperationResultKind.Failed,
            $"Operation not found: {reason}",
            [new DiagnosticFinding("F-001", DiagnosticSeverity.Error, "Operation not found", reason, "Run --list-ops to see the available operations.")],
            [], DateTimeOffset.Now, DateTimeOffset.Now);
}
