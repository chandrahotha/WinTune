using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// Approval and governance must not depend on an operation having a preview.
/// </summary>
/// <remarks>
/// The gate used to be nested inside "a preview exists", so a policy that marked a preview-less operation
/// SecondApproval or Prohibited silently did nothing to it. A consent control that only applies to some
/// operations is worse than none, because it reads as authoritative.
/// </remarks>
public sealed class ApprovalWithoutPreviewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-nopreview-{Guid.NewGuid():N}");
    private readonly JsonlLogger _log;

    public ApprovalWithoutPreviewTests()
    {
        Directory.CreateDirectory(_root);
        _log = new JsonlLogger(Path.Combine(_root, "l.jsonl"));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private OperationContext NewContext() => new("test", _log);

    private static CatalogOperation Operation(string id, Action onRun, OperationRisk risk = OperationRisk.Safe) =>
        new(id, id, "Test", ProTier.Community, false, risk == OperationRisk.ReadOnly,
            (ctx, _) =>
            {
                onRun();
                return Task.FromResult(ctx.Complete(OperationResultKind.Completed, $"{id} ran."));
            },
            risk);

    private ExecutionApprovalService ApprovalsRequiring(string operationId, ApprovalRequirement requirement)
    {
        var approvals = new ExecutionApprovalService(_root, _log);
        approvals.SetPolicy(ExecutionApprovalService.Default with
        {
            Requirements = new Dictionary<string, ApprovalRequirement>(StringComparer.OrdinalIgnoreCase)
            {
                [operationId] = requirement
            },
            Identity = new TechnicianIdentity("tech", "DEADBEEFDEADBEEF", DateTimeOffset.UtcNow)
        }, NewContext());
        return approvals;
    }

    [Fact]
    public async Task SecondApprovalIsEnforcedWithoutAPreview()
    {
        var approvals = ApprovalsRequiring("no-preview-op", ApprovalRequirement.SecondApproval);
        var ran = false;
        var operation = Operation("no-preview-op", () => ran = true);
        var engine = new OperationEngine(OperationCatalog.ForTesting([operation]), _log, approvals);

        var result = await engine.ExecuteAsync(operation, approvedPreview: null);

        Assert.False(ran);
        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        Assert.Contains("not approved", result.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AProhibitedOperationIsRefusedWithoutAPreview()
    {
        var approvals = ApprovalsRequiring("no-preview-op", ApprovalRequirement.Prohibited);
        var ran = false;
        var operation = Operation("no-preview-op", () => ran = true);
        var engine = new OperationEngine(OperationCatalog.ForTesting([operation]), _log, approvals);

        var result = await engine.ExecuteAsync(operation, approvedPreview: null);

        Assert.False(ran);
        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        Assert.Contains("Prohibited", result.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RestrictToApprovedRefusesAnOperationThatIsNotOnTheList()
    {
        var allowedRan = false;
        var blockedRan = false;
        var allowed = Operation("allowed-op", () => allowedRan = true);
        var blocked = Operation("blocked-op", () => blockedRan = true);
        var catalog = OperationCatalog.ForTesting([allowed, blocked]);

        var governance = new OperationGovernanceService(_root, _log);
        var saved = governance.Save(
            new OperationGovernance { Approved = ["allowed-op"], RestrictToApproved = true },
            catalog, NewContext());
        Assert.Equal(OperationResultKind.Completed, saved.Kind);

        var engine = new OperationEngine(catalog, _log, approvals: null, governance);

        var refused = await engine.ExecuteAsync(blocked, approvedPreview: null);
        var permitted = await engine.ExecuteAsync(allowed, approvedPreview: null);

        Assert.False(blockedRan);
        Assert.True(allowedRan);
        Assert.Equal(OperationResultKind.UserActionRequired, refused.Kind);
        Assert.Contains("approved", refused.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(OperationResultKind.Completed, permitted.Kind);
    }

    [Fact]
    public async Task AnExcludedOperationIsRefusedEvenWhenItIsAlsoApproved()
    {
        var ran = false;
        var operation = Operation("both-lists", () => ran = true);
        var catalog = OperationCatalog.ForTesting([operation]);

        var governance = new OperationGovernanceService(_root, _log);
        governance.Save(
            new OperationGovernance
            {
                Approved = ["both-lists"],
                Excluded = ["both-lists"],
                RestrictToApproved = true
            },
            catalog, NewContext());

        var engine = new OperationEngine(catalog, _log, approvals: null, governance);
        var result = await engine.ExecuteAsync(operation, approvedPreview: null);

        Assert.False(ran);
        Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
        Assert.Contains("excluded", result.Summary, StringComparison.OrdinalIgnoreCase);
    }
}
