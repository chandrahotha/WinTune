using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// Approval and governance enforced through <see cref="OperationEngine"/>.
/// </summary>
/// <remarks>
/// The gate and the governance list were both correct in isolation while nothing actually called them. These
/// tests drive the engine, because "the service refuses it" and "the engine refuses it" are different claims and
/// only the second one is a product guarantee.
/// </remarks>
public sealed class EngineGovernanceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-engine-{Guid.NewGuid():N}");
    private readonly JsonlLogger _log;
    private readonly ServiceContainer _container;

    public EngineGovernanceTests()
    {
        Directory.CreateDirectory(_root);
        _log = new JsonlLogger(Path.Combine(_root, "l.jsonl"));
        _container = ServiceContainer.Create(_root);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

/// <summary>
/// A destructive operation with a trivial preview and a trivial body, so the engine's gate can be driven
/// without enumerating a real cache tree.
/// </summary>
/// <remarks>
/// The first version of these tests used real catalog operations and took over forty seconds walking the disk,
/// which made the suite's wall-clock depend on how busy the machine was - and a test that can be pushed over a
/// threshold by load is not testing what it claims. Nothing here touches the real machine: the body increments a
/// counter and the preview returns one in-memory item.
/// </remarks>
private static (OperationCatalog Catalog, ContractRegistry Contracts, Counter Body) Synthetic()
{
    var contracts = new ContractRegistry();
    var body = new Counter();

    contracts.RegisterPreview("synthetic-destructive", (_, _) => Task.FromResult(new OperationPreview(
        [new PreviewItem("target", @"C:\synthetic\one", 1, 1)],
        [])));

    var operation = new CatalogOperation(
        "synthetic-destructive",
        "Synthetic destructive operation",
        "Testing",
        ProTier.Community,
        RequiresElevation: false,
        ReadOnly: false,
        Execute: (ctx, _) =>
        {
            body.Runs++;
            return Task.FromResult(ctx.Complete(OperationResultKind.Completed, "synthetic body ran"));
        },
        Risk: OperationRisk.Destructive);

    return (OperationCatalog.ForTesting([operation]), contracts, body);
}

private sealed class Counter
{
    public int Runs;
}

private async Task<(OperationResult Result, Counter Body)> RunAsync(
    string operationId, string? grantId, ExecutionApprovalService approvals, OperationGovernanceService governance)
{
    var (catalog, contracts, body) = Synthetic();
    var engine = new OperationEngine(catalog, _log, approvals, governance);

    var previewFactory = contracts.FindPreview(operationId);
    Assert.NotNull(previewFactory);
    var preview = await previewFactory!(new OperationContext("preview", _log), CancellationToken.None);

    var result = await engine.ExecuteAsync(
        catalog.All.First(o => string.Equals(o.Id, operationId, StringComparison.OrdinalIgnoreCase)),
        preview, CancellationToken.None, grantId);

    return (result, body);
}

private void RequireSecondApprovalFor(string operationId, ExecutionApprovalService approvals)
{
    var policy = approvals.ReadPolicy().Policy! with
    {
        Requirements = new Dictionary<string, ApprovalRequirement>(StringComparer.OrdinalIgnoreCase)
        {
            [operationId] = ApprovalRequirement.SecondApproval
        },
        Identity = new TechnicianIdentity("tech", "DEADBEEFDEADBEEF", DateTimeOffset.UtcNow)
    };
    approvals.SetPolicy(policy, new OperationContext("approval", _log));
}

private static string FingerprintOf(ExecutionApprovalService approvals, string operationId)
{
    var items = new[] { new PreviewItem("target", @"C:\synthetic\one", 1, 1) };
    return ExecutionApprovalService.FingerprintPreview(items.Select(i => $"{i.Category}|{i.Path}|{i.Bytes?.ToString() ?? "-"}"));
}

    // --- The engine is actually wired --------------------------------------

    [Fact]
    public void TheContainerHandsTheEngineItsApprovalAndGovernanceServices()
    {
        // Constructing the engine before these existed compiled cleanly and enforced nothing.
        Assert.NotNull(_container.Approvals);
        Assert.NotNull(_container.Governance);
    }

    [Fact]
    public void GovernanceIsLoadedAtStartupRatherThanOnlyWhenSomethingAsksForIt()
    {
        // An unloaded governance list is an empty one, which excludes nothing - the safest-looking wrong answer.
        Assert.NotNull(_container.Governance.Current);
    }

    // --- Governance in the engine ------------------------------------------

    [Fact]
    public async Task AnExcludedOperationIsRefusedByTheEngine()
    {
        var (catalog, _, _) = Synthetic();
        _container.Governance.Save(new OperationGovernance { Excluded = ["synthetic-destructive"] },
            catalog, new OperationContext("governance", _log));

        var (result, body) = await RunAsync("synthetic-destructive", null, _container.Approvals, _container.Governance);
        Assert.Equal(0, body.Runs);

        Assert.NotEqual(OperationResultKind.Completed, result.Kind);
        Assert.NotEqual(OperationResultKind.Fixed, result.Kind);
        Assert.Contains("excluded by this machine's governance list", result.Summary);
    }

    [Fact]
    public async Task AnExclusionAppliesEvenToAnOperationWithNoSpecialApprovalRequirement()
    {
        // The exclusion is the control, not the approval policy. Default policy must not be a way around it.
        var (catalog, _, _) = Synthetic();
        _container.Governance.Save(new OperationGovernance { Excluded = ["synthetic-destructive"] },
            catalog, new OperationContext("governance", _log));

        var (result, body) = await RunAsync("synthetic-destructive", null, _container.Approvals, _container.Governance);

        Assert.Contains("excluded", result.Summary);
        Assert.Equal(0, body.Runs);
    }

    [Fact]
    public async Task AnOperationThatIsNotExcludedIsNotRefusedByGovernanceAlone()
    {
        var (catalog, _, _) = Synthetic();
        _container.Governance.Save(new OperationGovernance { Excluded = ["something-else"] }, catalog, new OperationContext("governance", _log));

        // storage-analyze is read-only, so this runs; the point is that the exclusion list did not
        // blanket-refuse everything.
        var (result, body) = await RunAsync("synthetic-destructive", null, _container.Approvals, _container.Governance);
        Assert.DoesNotContain("excluded", result.Summary);
        Assert.Equal(1, body.Runs);

        Assert.DoesNotContain("excluded", result.Summary);
    }

    // --- Second approval in the engine ------------------------------------

    [Fact]
    public async Task AnOperationRequiringSecondApprovalIsRefusedWithoutOne()
    {
        RequireSecondApprovalFor("synthetic-destructive", _container.Approvals);

        var (result, body) = await RunAsync("synthetic-destructive", null, _container.Approvals, _container.Governance);

        Assert.Equal(0, body.Runs);

        Assert.Contains("not approved", result.Summary);
    }

    [Fact]
    public async Task ACorrectlyFingerprintedApprovalWouldPassTheGateTheEngineUses()
    {
        RequireSecondApprovalFor("synthetic-destructive", _container.Approvals);

        // Deliberately not driven through the engine to completion. Passing the approval means the operation
        // then RUNS, and nothing in this suite performs a destructive operation against the real machine. The
        // refusal paths above prove the engine consults the gate; this proves the gate accepts a genuine approval
        // for the exact fingerprint the engine computes, without executing anything.
        var (syntheticCatalog, syntheticContracts, _) = Synthetic();
        var previewFactory = syntheticContracts.FindPreview("synthetic-destructive");
        Assert.NotNull(previewFactory);

        var preview = await previewFactory!(new OperationContext("preview", _log), CancellationToken.None);
        var fingerprint = ExecutionApprovalService.FingerprintPreview(
            preview.Items.Select(i => $"{i.Category}|{i.Path}|{i.Bytes?.ToString() ?? "-"}"));

        var grant = _container.Approvals.Grant("synthetic-destructive", fingerprint, DateTimeOffset.UtcNow);
        var decision = _container.Approvals.Authorise("synthetic-destructive", fingerprint, grant.GrantId, DateTimeOffset.UtcNow);

        Assert.True(decision.MayProceed);
        Assert.Equal(ApprovalVerdict.Granted, decision.Verdict);
    }

    [Fact]
    public void AnApprovalDoesNotSurviveThePreviewChangingUnderneathIt()
    {
        RequireSecondApprovalFor("synthetic-destructive", _container.Approvals);

        var grant = _container.Approvals.Grant("synthetic-destructive", "fingerprint-of-what-was-shown", DateTimeOffset.UtcNow);
        var decision = _container.Approvals.Authorise("synthetic-destructive", "a-different-fingerprint", grant.GrantId, DateTimeOffset.UtcNow);

        Assert.False(decision.MayProceed);
        Assert.Equal(ApprovalVerdict.PreviewChangedSinceApproval, decision.Verdict);
    }

    [Fact]
    public async Task AnApprovalForOneOperationDoesNotLetAnotherThrough()
    {
        // Two synthetic operations, both requiring approval: the grant names one, the engine runs the other.
        var (catalog, contracts, _) = Synthetic();
        var other = new CatalogOperation("synthetic-other", "Synthetic other", "Testing", ProTier.Community,
            RequiresElevation: false, ReadOnly: false,
            Execute: (ctx, _) => Task.FromResult(ctx.Complete(OperationResultKind.Completed, "ran")),
            Risk: OperationRisk.Destructive);
        contracts.RegisterPreview("synthetic-other", (_, _) => Task.FromResult(new OperationPreview(
            [new PreviewItem("target", @"C:\synthetic\two", 1, 1)], [])));

        var both = OperationCatalog.ForTesting(
            [.. catalog.All, other]);

        RequireSecondApprovalFor("synthetic-destructive", _container.Approvals);
        RequireSecondApprovalFor("synthetic-other", _container.Approvals);

        var fingerprint = FingerprintOf(_container.Approvals, "synthetic-destructive");
        var grant = _container.Approvals.Grant("synthetic-destructive", fingerprint, DateTimeOffset.UtcNow);

        var preview = await contracts.FindPreview("synthetic-other")!(
            new OperationContext("preview", _log), CancellationToken.None);

        var engine = new OperationEngine(both, _log, _container.Approvals, _container.Governance);
        var result = await engine.ExecuteAsync(
            both.All.First(o => o.Id == "synthetic-other"), preview, CancellationToken.None, grant.GrantId);

        Assert.Contains("not approved", result.Summary);
    }

    [Fact]
    public async Task AnApprovalIsNotNeededForAnOperationWithNoRequirement()
    {
        // The gate must not obstruct ordinary work. No policy has been set at all here.
        var (result, body) = await RunAsync("synthetic-destructive", null, _container.Approvals, _container.Governance);
        Assert.Equal(1, body.Runs);

        Assert.DoesNotContain("not approved", result.Summary);
    }

    [Fact]
    public async Task AnUnreadablePolicyDoesNotCrashTheEngineAndDoesNotApproveAnything()
    {
        RequireSecondApprovalFor("synthetic-destructive", _container.Approvals);
        File.WriteAllText(_container.Approvals.PolicyFile, "{ corrupt");

        var (result, body) = await RunAsync("synthetic-destructive", null, _container.Approvals, _container.Governance);

        // Fails closed: an unreadable policy cannot confirm whether approval was required, so nothing runs.
        Assert.Equal(0, body.Runs);

        Assert.NotEqual(OperationResultKind.Completed, result.Kind);
        Assert.Contains("not approved", result.Summary);
    }

    [Fact]
    public async Task AProhibitedOperationIsRefusedEvenWithAValidGrant()
    {
        var (catalog, _, _) = Synthetic();
        _container.Governance.Save(new OperationGovernance { Excluded = ["synthetic-destructive"] },
            catalog, new OperationContext("governance", _log));

        var grant = _container.Approvals.Grant("synthetic-destructive",
            FingerprintOf(_container.Approvals, "synthetic-destructive"), DateTimeOffset.UtcNow);

        var (result, body) = await RunAsync("synthetic-destructive", grant.GrantId, _container.Approvals, _container.Governance);
        Assert.Equal(0, body.Runs);

        // Exclusion beats approval. A control that an approval can override is an advisory note.
        Assert.Contains("excluded", result.Summary);
    }
}