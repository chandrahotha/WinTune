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

    public OperationEngine(OperationCatalog catalog, JsonlLogger logger)
    {
        _catalog = catalog;
        _logger = logger;
    }

    /// <summary>
    /// The full contract for one operation, including anything attached directly or registered globally.
    /// </summary>
    /// <remarks>
    /// This is the single place preview and verification are resolved from, so the engine, the interface and
    /// any test asking "what would this operation do?" all see the same answer. A contract that omitted the
    /// registered preview would make a destructive operation look unpreviewable to everything except the
    /// engine, which is exactly the kind of disagreement that hides a hole.
    /// </remarks>
    public static OperationContract ResolveContract(CatalogOperation operation) =>
        operation.ToContract() with
        {
            Preview = PreviewFor(operation),
            Verify = VerifyFor(operation)
        };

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
    public async Task<OperationResult> ExecuteAsync(CatalogOperation operation, CancellationToken ct = default)
    {
        var contract = ResolveContract(operation);
        var ctx = new OperationContext(contract.DisplayName, _logger);

        try
        {
            // --- Preconditions ------------------------------------------------
            ctx.Step("Preconditions");
            var blocked = CheckPreconditions(contract, ctx);
            if (blocked is not null) return blocked;

            // --- Preview ------------------------------------------------------
            // Enumerated for every operation that changes something, not only on request. Showing the user what
            // is about to happen is the point; making it opt-in is how a preview gets skipped.
            if (contract.Risk >= OperationRisk.Destructive && contract.SupportsPreview)
            {
                ctx.Step("Preview");
                var preview = await contract.Preview!(ctx, ct);
                ctx.Log(DiagnosticSeverity.Info, preview.Summary);
                foreach (var item in preview.Items)
                    ctx.Log(DiagnosticSeverity.Info, $"{item.Category}: {item.ItemCount:N0} item(s), {CleanupService.FormatBytes(item.Bytes ?? 0)} at {item.Path}");
                foreach (var note in preview.Notes)
                    ctx.Log(note.Severity, $"{note.Title}: {note.Detail}");
            }
            else if (contract.Risk >= OperationRisk.Destructive)
            {
                // Refused rather than silently performed. A destructive change with no way to show what it
                // would touch is exactly the case the preview exists to prevent.
                ctx.Find(DiagnosticSeverity.Error, "No preview available",
                    $"{contract.DisplayName} is classified as {contract.RiskLabel.ToLowerInvariant()} but does not implement a preview, so it will not run.",
                    "This is a product defect: every operation above Safe must be able to enumerate its targets.");
                return ctx.Complete(OperationResultKind.Failed,
                    $"{contract.DisplayName} was refused because it cannot show what it would change.");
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
        var preview = PreviewFor(operation);
        if (preview is null)
            return new OperationPreview([], [new DiagnosticFinding("F-001", DiagnosticSeverity.Warning, "No preview available", $"{operation.DisplayName} is read-only or does not enumerate its targets.")]);
        return await preview(new OperationContext(operation.DisplayName, _logger), ct);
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

    /// <summary>
    /// The preview implementation for an operation, if the service registered one.
    /// </summary>
    /// <remarks>
    /// Looked up from a registry the services populate, rather than declared in the catalog, so a preview cannot
    /// drift from the cleanup code it describes. Registration happens once at composition time.
    /// </remarks>
    private static Func<OperationContext, CancellationToken, Task<OperationPreview>>? PreviewFor(CatalogOperation operation) =>
        operation.Preview ?? (PreviewRegistry.TryGet(operation.Id, out var registered) ? registered : null);

    private static Func<OperationContext, CancellationToken, Task<VerificationOutcome>>? VerifyFor(CatalogOperation operation) =>
        operation.Verify ?? (VerifyRegistry.TryGet(operation.Id, out var registered) ? registered : null);

    /// <summary>Preview implementations, keyed by catalog id.</summary>
    internal static class PreviewRegistry
    {
        private static readonly Dictionary<string, Func<OperationContext, CancellationToken, Task<OperationPreview>>> Map =
            new(StringComparer.OrdinalIgnoreCase);

        public static void Register(string id, Func<OperationContext, CancellationToken, Task<OperationPreview>> preview)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("An id is required.", nameof(id));
            ArgumentNullException.ThrowIfNull(preview);
            Map[id] = preview;
        }

        public static bool TryGet(string id, out Func<OperationContext, CancellationToken, Task<OperationPreview>> preview) =>
            Map.TryGetValue(id, out preview!);

        public static IReadOnlyCollection<string> RegisteredIds => Map.Keys;
    }

    /// <summary>Verification implementations, keyed by catalog id.</summary>
    internal static class VerifyRegistry
    {
        private static readonly Dictionary<string, Func<OperationContext, CancellationToken, Task<VerificationOutcome>>> Map =
            new(StringComparer.OrdinalIgnoreCase);

        public static void Register(string id, Func<OperationContext, CancellationToken, Task<VerificationOutcome>> verify)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("An id is required.", nameof(id));
            ArgumentNullException.ThrowIfNull(verify);
            Map[id] = verify;
        }

        public static bool TryGet(string id, out Func<OperationContext, CancellationToken, Task<VerificationOutcome>> verify) =>
            Map.TryGetValue(id, out verify!);
    }

    private static OperationResult Rejection(string reason) =>
        new($"OP-{DateTime.Now:yyyyMMdd-HHmmss}", "Operation lookup", OperationResultKind.Failed,
            $"Operation not found: {reason}",
            [new DiagnosticFinding("F-001", DiagnosticSeverity.Error, "Operation not found", reason, "Run --list-ops to see the available operations.")],
            [], DateTimeOffset.Now, DateTimeOffset.Now);
}
