using System.Security.Cryptography;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// The two-phase approval gate.
/// </summary>
/// <remarks>
/// Most of these are about ways the gate could fail *open*, because that is the only direction that matters for a
/// consent mechanism. A gate that refuses too much is an annoyance; one that lets something through is a breach.
/// </remarks>
public sealed class ExecutionApprovalTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-approv-{Guid.NewGuid():N}");
    private readonly JsonlLogger _log;
    private readonly ExecutionApprovalService _service;

    public ExecutionApprovalTests()
    {
        Directory.CreateDirectory(_root);
        _log = new JsonlLogger(Path.Combine(_root, "l.jsonl"));
        _service = new ExecutionApprovalService(_root, _log);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private OperationContext NewContext() => new("approval", _log);

    private static string Pem()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return key.ExportSubjectPublicKeyInfoPem();
    }

    private ApprovalPolicy PolicyRequiring(params string[] operationIds) =>
        ExecutionApprovalService.Default with
        {
            Requirements = operationIds.ToDictionary(o => o, _ => ApprovalRequirement.SecondApproval, StringComparer.OrdinalIgnoreCase),
            Identity = new TechnicianIdentity("tech", "DEADBEEFDEADBEEF", DateTimeOffset.UtcNow)
        };

    private static string Fingerprint(params string[] items) => ExecutionApprovalService.FingerprintPreview(items);

    // --- Not required -------------------------------------------------------

    [Fact]
    public void AnOperationWithNoSpecialRequirementNeedsOnlyOrdinaryConsent()
    {
        var decision = _service.Authorise("storage-analyze", Fingerprint("a"), null, DateTimeOffset.UtcNow);

        Assert.True(decision.MayProceed);
        Assert.Equal(ApprovalVerdict.NotRequired, decision.Verdict);
    }

    // --- Prohibited ---------------------------------------------------------

    [Fact]
    public void AProhibitedOperationIsRefusedEvenWithAValidApproval()
    {
        // An approval must never be the thing that overrides a prohibition.
        _service.SetPolicy(ExecutionApprovalService.Default with
        {
            Requirements = new Dictionary<string, ApprovalRequirement>(StringComparer.OrdinalIgnoreCase)
            {
                ["docker-prune"] = ApprovalRequirement.Prohibited
            },
            Identity = new TechnicianIdentity("tech", "DEADBEEFDEADBEEF", DateTimeOffset.UtcNow)
        }, NewContext());

        var grant = _service.Grant("docker-prune", Fingerprint("x"), DateTimeOffset.UtcNow);
        var decision = _service.Authorise("docker-prune", Fingerprint("x"), grant.GrantId, DateTimeOffset.UtcNow);

        Assert.False(decision.MayProceed);
        Assert.Equal(ApprovalVerdict.Prohibited, decision.Verdict);
    }

    // --- Two phases, not two clicks ----------------------------------------

    [Fact]
    public void AnOperationRequiringApprovalRunsWithAGrantAndRefusesWithout()
    {
        _service.SetPolicy(PolicyRequiring("cleanup-deep"), NewContext());

        var without = _service.Authorise("cleanup-deep", Fingerprint("a"), null, DateTimeOffset.UtcNow);
        var grant = _service.Grant("cleanup-deep", Fingerprint("a"), DateTimeOffset.UtcNow);
        var with = _service.Authorise("cleanup-deep", Fingerprint("a"), grant.GrantId, DateTimeOffset.UtcNow);

        Assert.False(without.MayProceed);
        Assert.Equal(ApprovalVerdict.Granted, grant.Verdict);
        Assert.True(with.MayProceed);
    }

    [Fact]
    public void AnApprovalIsConsumedOnUseSoItCannotBeReplayed()
    {
        _service.SetPolicy(PolicyRequiring("cleanup-deep"), NewContext());
        var grant = _service.Grant("cleanup-deep", Fingerprint("a"), DateTimeOffset.UtcNow);

        Assert.True(_service.Authorise("cleanup-deep", Fingerprint("a"), grant.GrantId, DateTimeOffset.UtcNow).MayProceed);
        var second = _service.Authorise("cleanup-deep", Fingerprint("a"), grant.GrantId, DateTimeOffset.UtcNow);

        // A reusable grant is a standing permission, and there is no permission store here to revoke one.
        Assert.False(second.MayProceed);
        Assert.Equal(ApprovalVerdict.GrantUnknown, second.Verdict);
    }

    [Fact]
    public void AnApprovalForOneOperationDoesNotCarryToAnother()
    {
        _service.SetPolicy(PolicyRequiring("cleanup-deep", "recycle-bin"), NewContext());
        var grant = _service.Grant("cleanup-deep", Fingerprint("a"), DateTimeOffset.UtcNow);

        var decision = _service.Authorise("recycle-bin", Fingerprint("a"), grant.GrantId, DateTimeOffset.UtcNow);

        Assert.False(decision.MayProceed);
        Assert.Equal(ApprovalVerdict.GrantForAnotherOperation, decision.Verdict);
    }

    [Fact]
    public void AnApprovalDoesNotSurviveAChangeToWhatWouldBeRun()
    {
        // The whole point of fingerprinting the preview rather than naming the operation: approving a set of
        // paths must not authorise a different set.
        _service.SetPolicy(PolicyRequiring("cleanup-deep"), NewContext());
        var grant = _service.Grant("cleanup-deep", Fingerprint("a", "b"), DateTimeOffset.UtcNow);

        var decision = _service.Authorise("cleanup-deep", Fingerprint("a", "c"), grant.GrantId, DateTimeOffset.UtcNow);

        Assert.False(decision.MayProceed);
        Assert.Equal(ApprovalVerdict.PreviewChangedSinceApproval, decision.Verdict);
    }

    [Fact]
    public void AnApprovalSurvivesReorderingBecauseTheSameItemsAreStillOnScreen()
    {
        _service.SetPolicy(PolicyRequiring("cleanup-deep"), NewContext());
        var grant = _service.Grant("cleanup-deep", Fingerprint("b", "a"), DateTimeOffset.UtcNow);

        Assert.True(_service.Authorise("cleanup-deep", Fingerprint("a", "b"), grant.GrantId, DateTimeOffset.UtcNow).MayProceed);
    }

    [Fact]
    public void AnExpiredApprovalIsRefused()
    {
        _service.SetPolicy(PolicyRequiring("cleanup-deep"), NewContext());
        var now = DateTimeOffset.UtcNow;
        var grant = _service.Grant("cleanup-deep", Fingerprint("a"), now);

        var decision = _service.Authorise("cleanup-deep", Fingerprint("a"), grant.GrantId, now.AddMinutes(20));

        Assert.False(decision.MayProceed);
        Assert.Equal(ApprovalVerdict.GrantExpired, decision.Verdict);
    }

    [Fact]
    public void AGrantLifetimeLongerThanTheCeilingIsClamped()
    {
        // A policy file is editable. This stops "30 days" from meaning a month-long standing permission.
        var policy = PolicyRequiring("cleanup-deep") with { GrantLifetimeMinutes = 60 * 24 * 30 };

        Assert.Equal(ApprovalPolicy.MaxGrantLifetimeMinutes, policy.EffectiveGrantLifetimeMinutes);
        Assert.Equal(15, ExecutionApprovalService.Default.EffectiveGrantLifetimeMinutes);
    }

    // --- Fails closed -------------------------------------------------------

    [Fact]
    public void AnUnreadablePolicyRefusesRatherThanAllowingOperationsNeedingApproval()
    {
        // The worst combination: a corrupt file quietly removing a safety control.
        _service.SetPolicy(PolicyRequiring("cleanup-deep"), NewContext());
        File.WriteAllText(_service.PolicyFile, "{ corrupt");

        var withoutGrant = _service.Authorise("cleanup-deep", Fingerprint("a"), null, DateTimeOffset.UtcNow);
        var granting = _service.Grant("cleanup-deep", Fingerprint("a"), DateTimeOffset.UtcNow);
        var withRandomGrant = _service.Authorise("cleanup-deep", Fingerprint("a"), "anything", DateTimeOffset.UtcNow);

        Assert.Equal(ApprovalVerdict.PolicyUnreadable, withoutGrant.Verdict);
        Assert.False(withoutGrant.MayProceed);
        Assert.Equal(ApprovalVerdict.PolicyUnreadable, granting.Verdict);
        Assert.False(granting.MayProceed);
        Assert.Equal(ApprovalVerdict.PolicyUnreadable, withRandomGrant.Verdict);
        Assert.False(withRandomGrant.MayProceed);
    }

    [Fact]
    public void AnUnreadableGrantsFileRefusesRatherThanAllowingTheOperation()
    {
        _service.SetPolicy(PolicyRequiring("cleanup-deep"), NewContext());
        var grant = _service.Grant("cleanup-deep", Fingerprint("a"), DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(_root, "approval-grants.json"), "{ corrupt");

        Assert.False(_service.Authorise("cleanup-deep", Fingerprint("a"), grant.GrantId, DateTimeOffset.UtcNow).MayProceed);
    }

    [Fact]
    public void ApprovalCannotBeTakenAnonymously()
    {
        // An audit record of a privileged operation naming nobody is not an audit record.
        _service.SetPolicy(ExecutionApprovalService.Default with
        {
            Requirements = new Dictionary<string, ApprovalRequirement>(StringComparer.OrdinalIgnoreCase)
            {
                ["cleanup-deep"] = ApprovalRequirement.SecondApproval
            }
        }, NewContext());

        var decision = _service.Grant("cleanup-deep", Fingerprint("a"), DateTimeOffset.UtcNow);

        Assert.False(decision.MayProceed);
        Assert.Equal(ApprovalVerdict.NoIdentityDeclared, decision.Verdict);
    }

    [Fact]
    public void AnUnknownGrantIdIsRefusedRatherThanTreatedAsGoodEnough()
    {
        _service.SetPolicy(PolicyRequiring("cleanup-deep"), NewContext());

        var decision = _service.Authorise("cleanup-deep", Fingerprint("a"), "deadbeefcafe", DateTimeOffset.UtcNow);

        Assert.False(decision.MayProceed);
        Assert.Equal(ApprovalVerdict.GrantUnknown, decision.Verdict);
    }

    // --- Identity -----------------------------------------------------------

    [Fact]
    public void DeclaringAnIdentityRecordsAFingerprintRatherThanTheKey()
    {
        var pem = Pem();
        var result = _service.DeclareIdentity("sam", pem, NewContext());

        Assert.Equal(OperationResultKind.Completed, result.Kind);
        var (policy, failed) = _service.ReadPolicy();
        Assert.False(failed);
        Assert.Equal("sam", policy!.Identity!.DisplayName);
        Assert.Equal(16, policy.Identity.PublicKeyFingerprint.Length);
        Assert.DoesNotContain("BEGIN PUBLIC KEY", File.ReadAllText(_service.PolicyFile));
    }

    [Fact]
    public void AnUnreadableKeyIsNotRecorded()
    {
        var result = _service.DeclareIdentity("sam", "not a key", NewContext());

        Assert.Equal(OperationResultKind.Failed, result.Kind);
        Assert.Null(_service.ReadPolicy().Policy!.Identity);
    }

    [Fact]
    public void TheFingerprintIsStableForTheSameKeyAndDiffersForAnother()
    {
        using var a = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var b = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var fa = ExecutionApprovalService.Fingerprint(a.ExportSubjectPublicKeyInfoPem());
        var fb = ExecutionApprovalService.Fingerprint(b.ExportSubjectPublicKeyInfoPem());

        Assert.Equal(fa, ExecutionApprovalService.Fingerprint(a.ExportSubjectPublicKeyInfoPem()));
        Assert.NotEqual(fa, fb);
    }

    [Fact]
    public async Task TheReportSaysIdentityIsSelfDeclaredRatherThanAuthenticated()
    {
        _service.SetPolicy(PolicyRequiring("cleanup-deep"), NewContext());

        var ctx = NewContext();
        await _service.ReportAsync(ctx);

        Assert.Contains(ctx.Events,
            e => e.Message.Contains("attributable rather than authenticated", StringComparison.OrdinalIgnoreCase));
    }

    // --- Reporting ----------------------------------------------------------

    [Fact]
    public async Task AnUnreadablePolicyIsReportedAsAFailureRatherThanAsNoPolicy()
    {
        File.WriteAllText(_service.PolicyFile, "{ corrupt");

        var result = await _service.ReportAsync(NewContext());

        Assert.Equal(OperationResultKind.Failed, result.Kind);
    }

    [Fact]
    public async Task ADefaultPolicySaysNoOperationNeedsASecondApproval()
    {
        var result = await _service.ReportAsync(NewContext());

        Assert.Contains("No operation requires a second approval", result.Summary);
    }

    [Fact]
    public void EveryRefusalSaysWhatToDoNext()
    {
        _service.SetPolicy(PolicyRequiring("cleanup-deep"), NewContext());

        var noGrant = _service.Authorise("cleanup-deep", Fingerprint("a"), null, DateTimeOffset.UtcNow);
        var wrong = _service.Authorise("cleanup-deep", Fingerprint("z"), "nope", DateTimeOffset.UtcNow);

        Assert.All(new[] { noGrant, wrong }, d =>
        {
            Assert.False(string.IsNullOrWhiteSpace(d.NextAction));
            Assert.False(string.IsNullOrWhiteSpace(d.StateLabel));
        });
    }

    [Fact]
    public void ThePreviewFingerprintDependsOnContentAndNotOnOrder()
    {
        Assert.NotEqual(Fingerprint("a", "b"), Fingerprint("a", "c"));
        Assert.Equal(Fingerprint("a", "b"), Fingerprint("b", "a"));
        Assert.Equal(16, Fingerprint("a").Length);
    }
}