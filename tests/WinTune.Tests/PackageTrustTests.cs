using System.Security.Cryptography;
using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// Asymmetric package signing and the local trust store.
/// </summary>
/// <remarks>
/// The cases that matter are the ones where a package should be refused. A signing scheme that only has tests
/// for the happy path is not evidence it works.
/// </remarks>
public sealed class PackageTrustTests
{
    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"wintune-trust-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        catch (IOException) { }
    }

    private static (PackageTrustService Service, PackageSigner Signer, string Pem) NewService(string root)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = key.ExportSubjectPublicKeyInfoPem();
        return (new PackageTrustService(root, new JsonlLogger(Path.Combine(root, "l.jsonl"))),
                new PackageSigner(key), pem);
    }

    private static OperationContext NewContext(string root) => new("trust", new JsonlLogger(Path.Combine(root, "ctx.jsonl")));

    private const string Payload = """{"steps":[{"operationId":"storage-analyze"}],"name":"housekeeping"}""";

    // --- Accepted -----------------------------------------------------------

    [Fact]
    public void APackageSignedByATrustedPublisherIsAccepted()
    {
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));

            var check = service.Verify(signer.Sign("pkg-1", "acme", Payload));

            Assert.Equal(PackageVerdict.Accepted, check.Verdict);
            Assert.True(check.Accepted);
            Assert.Equal("Signature accepted", check.StateLabel);
            Assert.Equal("None. The package matches a publisher you have trusted.", check.NextAction);
        }
        finally { TryDelete(root); }
    }

    // --- Refusals -----------------------------------------------------------

    [Fact]
    public void AnAlteredPayloadIsRefusedEvenThoughTheSignatureIsStillValid()
    {
        // The signature covers the hash of the payload. Swapping the payload keeps a perfectly valid signature
        // object on the file while the contents no longer match it, which is the whole attack.
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));

            var signed = signer.Sign("pkg-1", "acme", Payload);
            var tampered = signed with { Payload = """{"steps":[{"operationId":"cleanup-deep"}],"name":"housekeeping"}""" };

            var check = service.Verify(tampered);

            Assert.Equal(PackageVerdict.PayloadAltered, check.Verdict);
            Assert.False(check.Accepted);
            Assert.Contains("Do not run it", check.NextAction);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AValidlySignedPackageFromAnUnknownPublisherIsRefused()
    {
        // Correctly signed by someone whose key this machine does not trust. Signature validity and trust are
        // different questions, and only one of them is about cryptography.
        var root = NewRoot();
        try
        {
            var (service, signer, _) = NewService(root);

            var check = service.Verify(signer.Sign("pkg-1", "stranger", Payload));

            Assert.Equal(PackageVerdict.UnknownPublisher, check.Verdict);
            Assert.Contains("not in the trust store", check.Detail);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ARevokedPublisherIsRefusedAndTheReasonIsGiven()
    {
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));
            service.Revoke("acme", "key reported stolen", NewContext(root));

            var check = service.Verify(signer.Sign("pkg-1", "acme", Payload));

            Assert.Equal(PackageVerdict.RevokedPublisher, check.Verdict);
            Assert.Contains("key reported stolen", check.Detail);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AnUnsignedPackageIsRefusedRatherThanTreatedAsHarmless()
    {
        var root = NewRoot();
        try
        {
            var (service, signer, _) = NewService(root);
            var signed = signer.Sign("pkg-1", "acme", Payload);

            var check = service.Verify(signed with { Signature = "" });

            Assert.Equal(PackageVerdict.SignatureMissing, check.Verdict);
            Assert.Contains("no verifiable origin", check.NextAction);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AnExpiredSignatureIsRefused()
    {
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));

            var signed = signer.Sign("pkg-1", "acme", Payload, DateTimeOffset.UtcNow.AddMinutes(-1));

            Assert.Equal(PackageVerdict.Expired, service.Verify(signed).Verdict);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ASignatureFromADifferentKeyIsRefused()
    {
        var root = NewRoot();
        try
        {
            var (service, signer, _) = NewService(root);
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            service.Trust("acme", other.ExportSubjectPublicKeyInfoPem(), NewContext(root));

            // Signed by a key nobody trusts as "acme".
            var check = service.Verify(signer.Sign("pkg-1", "acme", Payload));

            Assert.Equal(PackageVerdict.SignatureInvalid, check.Verdict);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ACorruptTrustStoreRefusesPackagesRatherThanTrustingNobodySilently()
    {
        // If the store cannot be read, "untrusted publisher" and "we could not read your trust list" are
        // indistinguishable from the package's side. Refusing is the only safe reading; treating it as an empty
        // store would still refuse, but would report the wrong reason and would overwrite the store on next write.
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));
            File.WriteAllText(service.TrustStoreFile, "{ this is not json");

            var check = service.Verify(signer.Sign("pkg-1", "acme", Payload));

            Assert.Equal(PackageVerdict.UnknownPublisher, check.Verdict);
            Assert.Contains("could not be read", check.Detail);
            Assert.True(service.ReadStore().ReadFailed);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AMalformedSignatureBlockIsRefusedAndSaysItIsNotTheSameAsValid()
    {
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));

            var check = service.Verify(signer.Sign("pkg-1", "acme", Payload) with { Signature = "not base64!!" });

            Assert.Equal(PackageVerdict.SignatureMalformed, check.Verdict);
            Assert.Contains("not the same as a valid one", check.NextAction);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AnUnsupportedAlgorithmIsNamedRatherThanAssumed()
    {
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));

            var check = service.Verify(signer.Sign("pkg-1", "acme", Payload) with { Algorithm = "rsa-md5" });

            Assert.Equal(PackageVerdict.AlgorithmUnsupported, check.Verdict);
            Assert.Contains("rsa-md5", check.Detail);
        }
        finally { TryDelete(root); }
    }

    // --- Trust store behaviour --------------------------------------------

    [Fact]
    public void AKeyThatCannotBeReadIsNotAddedToTheTrustStore()
    {
        var root = NewRoot();
        try
        {
            var (service, signer, _) = NewService(root);

            var result = service.Trust("acme", "-----BEGIN PUBLIC KEY-----\nnot a key\n-----END PUBLIC KEY-----", NewContext(root));

            Assert.Equal(OperationResultKind.Failed, result.Kind);
            Assert.Empty(service.ReadStore().Publishers);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void TrustingTheSamePublisherTwiceReplacesRatherThanDuplicates()
    {
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));
            using var replacement = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            service.Trust("acme", replacement.ExportSubjectPublicKeyInfoPem(), NewContext(root));

            var (publishers, failed) = service.ReadStore();
            Assert.False(failed);
            Assert.Single(publishers);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void RevokingAPublisherKeepsItInTheStoreSoTheReasonStaysReadable()
    {
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));
            service.Revoke("acme", "key reported stolen", NewContext(root));

            var (publishers, _) = service.ReadStore();
            var publisher = Assert.Single(publishers);

            Assert.True(publisher.Revoked);
            Assert.False(publisher.IsUsable);
            Assert.Equal("key reported stolen", publisher.RevocationReason);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void RevokingAPublisherThatIsNotThereChangesNothing()
    {
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));

            var result = service.Revoke("nobody", "no reason", NewContext(root));

            Assert.Equal(OperationResultKind.Failed, result.Kind);
            Assert.Single(service.ReadStore().Publishers);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void TheTrustStoreSurvivesANewServiceInstance()
    {
        // Trust that vanishes between runs is not trust, it is a temporary mood.
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));

            var reopened = new PackageTrustService(root, new JsonlLogger(Path.Combine(root, "l2.jsonl")));

            Assert.Equal(PackageVerdict.Accepted, reopened.Verify(signer.Sign("pkg-1", "acme", Payload)).Verdict);
        }
        finally { TryDelete(root); }
    }

    // --- The boundary the plan asks for -------------------------------------

    [Fact]
    public void VerificationNeverStatesThatAPackageIsSafeToRun()
    {
        // The plan requires asymmetric signatures for anything a third party might verify. It does not make a
        // signature a safety judgement, and a verdict of "accepted" must not be phrased as one: a correctly signed
        // package can still ask for something destructive.
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));

            var check = service.Verify(signer.Sign("pkg-1", "acme", Payload));

            Assert.Equal("Signature accepted", check.StateLabel);
            Assert.DoesNotContain("safe", check.StateLabel, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("trusted to run", check.NextAction, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void TheTrustServiceHasNoMethodThatExecutesAPackage()
    {
        // Verification and execution are separated so that this class cannot grow a run path by accident.
        var methods = typeof(PackageTrustService).GetMethods(
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(m => m.Name)
            .ToList();

        Assert.DoesNotContain(methods, n => n.Contains("Run", StringComparison.OrdinalIgnoreCase)
                                          || n.Contains("Execute", StringComparison.OrdinalIgnoreCase)
                                          || n.Contains("Apply", StringComparison.OrdinalIgnoreCase)
                                          || n.Contains("Launch", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void VerificationDoesNotChangeTheFileItChecked()
    {
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));

            var path = Path.Combine(root, "pkg" + ".wtpkg");
            var before = signer.Sign("pkg-1", "acme", Payload);
            File.WriteAllText(path, JsonSerializer.Serialize(before));
            var hashBefore = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

            service.VerifyFile(path);

            Assert.Equal(hashBefore, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AFileThatDoesNotExistIsRefusedRatherThanThrowing()
    {
        var root = NewRoot();
        try
        {
            var (service, signer, _) = NewService(root);

            var check = service.VerifyFile(Path.Combine(root, "absent.wtpkg"));

            Assert.False(check.Accepted);
            Assert.Contains("No such file", check.Detail);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void PemHeadersAreStrippedBeforeTheKeyIsRead()
    {
        var pem = "-----BEGIN PUBLIC KEY-----\nMIIB\n-----END PUBLIC KEY-----";
        Assert.Equal("MIIB", PackageTrustService.StripPem(pem));
    }

    // --- Scanning the fixed package directory ------------------------------

    [Fact]
    public async Task EveryPackageInTheDirectoryIsVerifiedNotJustTheOneNamed()
    {
        // The directory is fixed so no caller can point verification at one convenient package and away from
        // another. Checking all of them is what makes that meaningful.
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));
            Directory.CreateDirectory(service.PackagesDirectory);

            File.WriteAllText(Path.Combine(service.PackagesDirectory, "good.wtpkg"),
                JsonSerializer.Serialize(signer.Sign("good", "acme", Payload)));
            File.WriteAllText(Path.Combine(service.PackagesDirectory, "bad.wtpkg"),
                JsonSerializer.Serialize(signer.Sign("bad", "stranger", Payload)));

            var ctx = NewContext(root);
            var result = await service.VerifyAllAsync(ctx);

            Assert.Equal(OperationResultKind.UserActionRequired, result.Kind);
            Assert.Contains("1 of 2", result.Summary);
            Assert.Contains("bad", result.Summary);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task AnEmptyPackageDirectoryIsReportedRatherThanAsASuccessWithNothingInIt()
    {
        var root = NewRoot();
        try
        {
            var (service, signer, _) = NewService(root);
            Directory.CreateDirectory(service.PackagesDirectory);

            var result = await service.VerifyAllAsync(NewContext(root));

            Assert.Equal("There are no packages to verify.", result.Summary);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task AValidSignatureIsNotPresentedAsClearedToRun()
    {
        // The distinction the plan depends on: a signature establishes provenance, not safety. A package signed by
        // a publisher you trust can still contain a destructive runbook.
        var root = NewRoot();
        try
        {
            var (service, signer, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));
            Directory.CreateDirectory(service.PackagesDirectory);
            File.WriteAllText(Path.Combine(service.PackagesDirectory, "good.wtpkg"),
                JsonSerializer.Serialize(signer.Sign("good", "acme", Payload)));

            var ctx = NewContext(root);
            var result = await service.VerifyAllAsync(ctx);

            Assert.Contains("does not mean the operations inside it are safe to run", result.NextAction + string.Join(" ", ctx.Events.Select(e => e.Message)));
            Assert.DoesNotContain("safe to run", result.Summary);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task ThePublisherListNamesRevokedPublishersAndTheReason()
    {
        var root = NewRoot();
        try
        {
            var (service, _, pem) = NewService(root);
            service.Trust("acme", pem, NewContext(root));
            service.Revoke("acme", "key reported stolen", NewContext(root));

            var result = await service.ListPublishersAsync(NewContext(root));

            Assert.Contains("0 trusted, 1 revoked", result.Summary);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task AnEmptyTrustStoreIsReportedAsNothingTrustedRatherThanEverythingTrusted()
    {
        var root = NewRoot();
        try
        {
            var (service, _, _) = NewService(root);

            var result = await service.ListPublishersAsync(NewContext(root));

            Assert.Equal("No publishers are trusted on this machine.", result.Summary);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public async Task AnUnreadableTrustStoreFailsRatherThanReportingAnEmptyList()
    {
        // "No publishers are trusted" and "we cannot read the publishers you trust" are different facts, and the
        // second one must not be reported as the first.
        var root = NewRoot();
        try
        {
            var (service, _, _) = NewService(root);
            Directory.CreateDirectory(root);
            File.WriteAllText(service.TrustStoreFile, "{ broken");

            var result = await service.ListPublishersAsync(NewContext(root));

            Assert.Equal(OperationResultKind.Failed, result.Kind);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void RoundTripSigningAndVerificationWorksAgainstTheRealWindowsCryptoProvider()
    {
        // Exercises CNG rather than a managed stub, so a key format the store cannot read is caught here rather
        // than by the first person who tries to trust a real publisher.
        var root = NewRoot();
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var pem = key.ExportSubjectPublicKeyInfoPem();
            var service = new PackageTrustService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));
            service.Trust("roundtrip", pem, NewContext(root));

            using var signer = new PackageSigner(key);
            var signed = signer.Sign("p", "roundtrip", Payload);

            Assert.Equal(256, Convert.FromBase64String(signed.Signature).Length * 8 / 2);
            Assert.Equal(PackageVerdict.Accepted, service.Verify(signed).Verdict);
        }
        finally { TryDelete(root); }
    }
}