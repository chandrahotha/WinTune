using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

public sealed class ProLicensingServiceTests
{
    private static ProLicensingService NewService(out string root)
    {
        root = Path.Combine(Path.GetTempPath(), $"wintune-license-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var logger = new JsonlLogger(Path.Combine(root, "license-test.jsonl"));
        return new ProLicensingService(logger, root);
    }

    [Fact]
    public void TheRuntimeVerifierCannotMintAKey()
    {
        // Issuing lives in LicenseKeyIssuer, which is internal. The service the product actually runs exposes
        // no method that produces a key, so nothing reachable from the shipped public API can grant an edition.
        // The signing secret still ships and verification is still symmetric - that limitation is documented on
        // LicenseKeyIssuer and is not something this test claims to solve.
        var publicMembers = typeof(ProLicensingService)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Select(m => m.Name)
            .ToList();

        Assert.DoesNotContain("CreateKey", publicMembers);
        Assert.DoesNotContain(publicMembers, n => n.Contains("Create", StringComparison.OrdinalIgnoreCase));
        Assert.False(typeof(ProLicensingService).IsPublic
            && typeof(LicenseKeyIssuer).IsPublic,
            "LicenseKeyIssuer must not be part of the shipped public surface.");
    }

    [Fact]
    public void AKeyWithATamperedTierIsRejected()
    {
        // The property HMAC actually provides: a body edited after signing no longer verifies. Swapping Pro for
        // Enterprise is the attack this stops. It does not stop someone who can re-sign, which is why the
        // scheme is documented as tamper-evident rather than tamper-proof.
        var key = LicenseKeyIssuer.CreateKey(ProTier.Pro, "Acme Corp");
        var parts = key.Split('.');
        var body = System.Text.Encoding.UTF8.GetString(Decode(parts[0]));
        var tampered = body.Replace("\"Pro\"", "\"Enterprise\"");
        var forged = "WT1-LIC1" + Encode(System.Text.Encoding.UTF8.GetBytes(tampered)) + "." + parts[1];

        var service = NewService(out var root);
        try
        {
            var status = service.Verify(forged);

            Assert.False(status.Valid);
            Assert.Equal(ProTier.Community, status.Tier);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    private static byte[] Decode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - (padded.Length % 4)) % 4);
        return Convert.FromBase64String(padded);
    }

    private static string Encode(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [Fact]
    public void CreateKey_RoundTripsThroughVerify()
    {
        var service = NewService(out var root);
        try
        {
            var key = LicenseKeyIssuer.CreateKey(ProTier.Pro, "Acme Corp");

            var status = service.Verify(key);

            Assert.True(status.Valid, status.Reason);
            Assert.Equal(ProTier.Pro, status.Tier);
            Assert.Equal("Acme Corp", status.Licensee);
            Assert.False(status.IsExpired);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void CreateKey_RejectsFreeTierBecauseThereIsNothingToUnlock()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LicenseKeyIssuer.CreateKey(ProTier.Community, "Nobody"));
    }

    [Fact]
    public void Verify_RejectsTamperedSignature()
    {
        var service = NewService(out var root);
        try
        {
var key = LicenseKeyIssuer.CreateKey(ProTier.Pro, "Acme");
        var dot = key.IndexOf('.');
        var signature = Decode(key[(dot + 1)..]);

        // Mutate the decoded bytes, not the encoded text.
        //
        // The signature is 32 bytes, so unpadded base64url is 43 characters and the final character carries two
        // bits that no byte uses. FromBase64String discards them, so replacing that character can leave the
        // decoded signature byte-for-byte identical - and the HMAC then still verifies. Flipping the last
        // character happened to be a no-op roughly a quarter of the time, which is why this test failed
        // intermittently and looked like infrastructure flakiness. It was the mutation, not the harness.
        signature[0] ^= 0x01;
        var flipped = key[..(dot + 1)] + Encode(signature);

        Assert.NotEqual(key, flipped);
        Assert.NotEqual(key[(dot + 1)..], flipped[(dot + 1)..]);

        var status = service.Verify(flipped);

            // The property that matters is that tampering is rejected, and that the key does not unlock.
            // Asserting a specific reason string made this brittle: which branch fires depends on what the
            // altered byte happens to decode to, which is not the thing under test.
            Assert.False(status.Valid);
            Assert.Equal(ProTier.Community, status.Tier);
            Assert.False(status.IsPaid);
            Assert.NotNull(status.Reason);
            Assert.NotEqual(string.Empty, status.Reason);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Verify_RejectsKeyWithoutExpectedPrefix()
    {
        var service = NewService(out var root);
        try
        {
            var status = service.Verify("NOT-A-KEY");

            Assert.False(status.Valid);
            Assert.Contains(ProLicensingService.KeyPrefix, status.Reason);
        }
        finally { TryDelete(root); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("WT1-")]
    [InlineData("WT1-LIC1")]
    [InlineData("WT1-LIC1notbase64!.sig")]
    [InlineData("WT1-LIC1abc")]
    public void Verify_RejectsMalformedKeysWithoutThrowing(string? key)
    {
        var service = NewService(out var root);
        try
        {
            var status = service.Verify(key);

            Assert.False(status.Valid);
            Assert.False(string.IsNullOrWhiteSpace(status.Reason));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Verify_RejectsImplausiblyLongKey()
    {
        var service = NewService(out var root);
        try
        {
            var status = service.Verify(ProLicensingService.KeyPrefix + new string('A', ProLicensingService.MaxKeyLength + 1));

            Assert.False(status.Valid);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Verify_ReportsExpiredKeyAsInvalid()
    {
        var service = NewService(out var root);
        try
        {
            var key = LicenseKeyIssuer.CreateKey(ProTier.Pro, "Acme", DateTimeOffset.UtcNow.AddDays(-1));

            var status = service.Verify(key);

            Assert.False(status.Valid);
            Assert.True(status.IsExpired);
            Assert.Contains("expired", status.Reason, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Install_WritesKeyAndCurrentReadsItBack()
    {
        var service = NewService(out var root);
        try
        {
            var key = LicenseKeyIssuer.CreateKey(ProTier.Enterprise, "Globex");

            var install = service.Install(key);

            Assert.Equal(OperationResultKind.Fixed, install.Kind);
            Assert.True(File.Exists(service.KeyPath));
            var current = service.Current();
            Assert.True(current.Valid, current.Reason);
            Assert.Equal(ProTier.Enterprise, current.Tier);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Install_RejectsInvalidKeyAndWritesNothing()
    {
        var service = NewService(out var root);
        try
        {
            var install = service.Install("WT1-LIC1garbage.garbage");

            Assert.Equal(OperationResultKind.Failed, install.Kind);
            Assert.False(File.Exists(service.KeyPath));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Uninstall_RemovesKeyAndReturnsToFree()
    {
        var service = NewService(out var root);
        try
        {
            service.Install(LicenseKeyIssuer.CreateKey(ProTier.Pro, "Acme"));
            Assert.True(service.Current().Valid);

            var removed = service.Uninstall();

            Assert.Equal(OperationResultKind.Completed, removed.Kind);
            Assert.False(File.Exists(service.KeyPath));
            Assert.False(service.Current().Valid);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void IsUnlocked_RefusesPaidTierWithoutLicense()
    {
        var service = NewService(out var root);
        try
        {
            var unlocked = service.IsUnlocked(ProTier.Pro, out var message);

            Assert.False(unlocked);
            Assert.Contains("Community", message);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void IsUnlocked_ProLicenseDoesNotUnlockEnterprise()
    {
        var service = NewService(out var root);
        try
        {
            service.Install(LicenseKeyIssuer.CreateKey(ProTier.Pro, "Acme"));

            var unlocked = service.IsUnlocked(ProTier.Enterprise, out var message);

            Assert.False(unlocked);
            Assert.Contains("Enterprise", message);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void IsUnlocked_EnterpriseLicenseUnlocksPro()
    {
        var service = NewService(out var root);
        try
        {
            service.Install(LicenseKeyIssuer.CreateKey(ProTier.Enterprise, "Globex"));

            Assert.True(service.IsUnlocked(ProTier.Pro, out _));
            Assert.True(service.IsUnlocked(ProTier.Enterprise, out _));
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void Current_ReportsFreeWhenNoKeyInstalled()
    {
        var service = NewService(out var root);
        try
        {
            var status = service.Current();

            Assert.False(status.Valid);
            Assert.Equal(ProTier.Community, status.Tier);
            Assert.Equal("WinTune Community", status.TierLabel);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void TheLicenseGateMessageIsASentenceRatherThanTwoClausesRunTogether()
    {
        var service = NewService(out var root);
        try
        {
            // This previously produced "Requires WinTune Pro is needed for this", because the requirement
            // text already contains "Requires" and the caller appended "is needed for this".
            Assert.False(service.IsUnlocked(ProTier.Pro, out var message));

            Assert.DoesNotContain("Requires WinTune Pro is needed", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Required WinTune Pro is", message, StringComparison.OrdinalIgnoreCase);
            // It should still say which tier is needed and what is active.
            Assert.Contains("WinTune Pro", message, StringComparison.Ordinal);
            Assert.Contains("Community", message, StringComparison.Ordinal);
        }
        finally { TryDelete(root); }
    }




    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
    }
}