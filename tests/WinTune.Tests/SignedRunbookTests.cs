using System.Security.Cryptography;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// Signed runbook admission: what runs, and more importantly what never gets to run.
/// </summary>
public sealed class SignedRunbookTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-srb-{Guid.NewGuid():N}");
    private readonly JsonlLogger _log;
    private readonly PackageTrustService _packages;
    private readonly ECDsa _key;
    private readonly PackageSigner _signer;

    public SignedRunbookTests()
    {
        Directory.CreateDirectory(_root);
        _log = new JsonlLogger(Path.Combine(_root, "l.jsonl"));
        _packages = new PackageTrustService(_root, _log);
        _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _signer = new PackageSigner(_key);
    }

    public void Dispose()
    {
        _signer.Dispose();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private SignedRunbookRunner NewRunner()
    {
        // Taken from the real container so the catalog is the production one: these tests are about what a signed
        // package can reach, and a hand-built catalog would not answer that.
        var container = ServiceContainer.Create(_root);
        return new SignedRunbookRunner(_packages, container.Runbooks, container.Catalog, _log);
    }

    private OperationContext NewContext() => new("signed-runbook", _log);

    /// <summary>Builds a runbook payload naming real catalog operations.</summary>
    private static string Payload(params string[] operationIds)
    {
        var steps = string.Join(",", operationIds.Select(id => $$"""{"operationId":"{{id}}"}"""));
        return $$"""{"name":"signed","description":"d","steps":[{{steps}}]}""";
    }

    private void TrustAcme() => _packages.Trust("acme", _signer.PublicKeyPem, NewContext());

    // --- Admission ----------------------------------------------------------

    [Fact]
    public void ACorrectlySignedRunbookFromATrustedPublisherIsAdmittedWithItsSteps()
    {
        TrustAcme();

        var admission = NewRunner().Admit(_signer.Sign("rb-1", "acme", Payload("storage-analyze", "system-diagnose")));

        Assert.True(admission.Admitted);
        Assert.Equal(["storage-analyze", "system-diagnose"], admission.StepOperationIds);
        Assert.Contains("still require their own preview", admission.Explanation);
    }

    [Fact]
    public void AnUntrustedPublisherIsRefusedAndContributesNoStepsAtAll()
    {
        // The property that matters: a refused package contributes zero operations. If the step list were parsed
        // before verification, a rejected package could still name what to run.
        var admission = NewRunner().Admit(_signer.Sign("rb-1", "stranger", Payload("storage-analyze")));

        Assert.False(admission.Admitted);
        Assert.Empty(admission.StepOperationIds);
        Assert.Contains("Nothing was run", admission.Summary);
    }

    [Fact]
    public void APackageNamingAnOperationThisBuildDoesNotHaveIsRefusedBeforeRunning()
    {
        // Discovered mid-run, this would leave the machine half-remediated by a runbook that was never going to
        // finish. Refusing up front costs nothing.
        TrustAcme();

        var admission = NewRunner().Admit(_signer.Sign("rb-1", "acme", Payload("storage-analyze", "not-a-real-operation")));

        Assert.False(admission.Admitted);
        Assert.Contains("not-a-real-operation", admission.Explanation);
        Assert.Contains("out of step", admission.Explanation);
        Assert.Empty(admission.StepOperationIds);
    }

    [Fact]
    public void AnAlteredPayloadIsRefused()
    {
        TrustAcme();
        var signed = _signer.Sign("rb-1", "acme", Payload("storage-analyze"));

        var admission = NewRunner().Admit(signed with { Payload = Payload("cleanup-deep") });

        Assert.False(admission.Admitted);
        Assert.Empty(admission.StepOperationIds);
    }

    [Fact]
    public void AValidSignatureOverAnUnreadablePayloadIsRefusedRatherThanRunPartially()
    {
        // Authorship verified, contents nonsense. Both halves matter and neither substitutes for the other.
        TrustAcme();

        var admission = NewRunner().Admit(_signer.Sign("rb-1", "acme", "{ not json"));

        Assert.False(admission.Admitted);
        Assert.Contains("not a readable runbook", admission.Explanation);
    }

    [Fact]
    public void AValidSignatureOverAnEmptyPayloadIsRefused()
    {
        TrustAcme();

        var admission = NewRunner().Admit(_signer.Sign("rb-1", "acme", """{"name":"x","description":"d","steps":[]}"""));

        Assert.False(admission.Admitted);
        Assert.Contains("no steps", admission.StateLabel, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void APayloadDeclaringMoreStepsThanTheLimitIsRefused()
    {
        // A publisher cannot make this machine parse an unbounded list. The cap is applied to the declaration
        // rather than discovered while executing step 200.
        TrustAcme();
        var many = Enumerable.Range(0, 201).Select(_ => "storage-analyze").ToArray();

        var admission = NewRunner().Admit(_signer.Sign("rb-1", "acme", Payload(many)));

        Assert.False(admission.Admitted);
        Assert.Contains("too many steps", admission.StateLabel, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ARunbookWhoseOrderConflictsIsRefusedBeforeAnyStepIsDispatched()
    {
        // repair-network before reset-network undoes itself. Checking after dispatch would mean the first step had
        // already run by the time anyone noticed.
        TrustAcme();

        var admission = NewRunner().Admit(_signer.Sign("rb-1", "acme", Payload("repair-network", "reset-network")));

        Assert.False(admission.Admitted);
        Assert.Contains("conflicting operation order", admission.StateLabel);
    }

    [Fact]
    public void AdmissionDoesNotExecuteAnything()
    {
        // Admit is the inspectable answer given before anyone commits to a change, so it must be inert.
        TrustAcme();
        var runner = NewRunner();

        var first = runner.Admit(_signer.Sign("rb-1", "acme", Payload("cleanup-deep")));
        var second = runner.Admit(_signer.Sign("rb-1", "acme", Payload("cleanup-deep")));

        Assert.Equal(first.Admitted, second.Admitted);
        Assert.Equal(first.StepOperationIds, second.StepOperationIds);
    }

    [Fact]
    public void EveryRefusalExplainsItselfRatherThanOnlySayingNo()
    {
        TrustAcme();
        var refused = new[]
        {
            NewRunner().Admit(_signer.Sign("a", "stranger", Payload("storage-analyze"))),
            NewRunner().Admit(_signer.Sign("b", "acme", Payload("nope"))),
            NewRunner().Admit(_signer.Sign("c", "acme", "{ not json"))
        };

        Assert.All(refused, a => Assert.False(string.IsNullOrWhiteSpace(a.Explanation)));
        Assert.All(refused, a => Assert.False(string.IsNullOrWhiteSpace(a.StateLabel)));
    }

    [Fact]
    public void RefusalUsesTheSpecificVerdictRatherThanAGenericFailure()
    {
        var unknown = NewRunner().Admit(_signer.Sign("a", "stranger", Payload("storage-analyze")));
        TrustAcme();
        var badOp = NewRunner().Admit(_signer.Sign("b", "acme", Payload("nope")));

        Assert.Equal(PackageVerdict.UnknownPublisher, unknown.Verdict);
        Assert.NotEqual(unknown.Verdict, badOp.Verdict);
    }
}