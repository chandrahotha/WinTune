using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>Why a package was refused. Every value names something a reader can act on.</summary>
public enum PackageVerdict
{
    Accepted,
    PayloadAltered,
    SignatureInvalid,
    UnknownPublisher,
    RevokedPublisher,
    SignatureMissing,
    SignatureMalformed,
    AlgorithmUnsupported,
    Expired
}

/// <summary>The result of checking one signed package.</summary>
public sealed record PackageCheck(
    string PackageId,
    PackageVerdict Verdict,
    string PublisherId,
    string? Detail,
    bool Executable)
{
    public bool Accepted => Verdict == PackageVerdict.Accepted;

    public string StateLabel => Verdict switch
    {
        PackageVerdict.Accepted => "Signature accepted",
        PackageVerdict.PayloadAltered => "Payload does not match its signature",
        PackageVerdict.SignatureInvalid => "Signature is not valid for this payload",
        PackageVerdict.UnknownPublisher => "Publisher is not in the local trust store",
        PackageVerdict.RevokedPublisher => "Publisher has been revoked",
        PackageVerdict.SignatureMissing => "Package is not signed",
        PackageVerdict.SignatureMalformed => "Signature block is malformed",
        PackageVerdict.AlgorithmUnsupported => "Signature algorithm is not supported",
        PackageVerdict.Expired => "Signature has expired",
        _ => "Unknown"
    };

    public string NextAction => Verdict switch
    {
        PackageVerdict.Accepted => "None. The package matches a publisher you have trusted.",
        PackageVerdict.PayloadAltered => "Do not run it. Re-obtain the package from the publisher; the contents do not match what was signed.",
        PackageVerdict.SignatureInvalid => "Do not run it. The payload or signature was changed after signing.",
        PackageVerdict.UnknownPublisher => "Inspect the publisher, then add their key to the trust store only if you trust them.",
        PackageVerdict.RevokedPublisher => "Do not run it. This publisher's key is on the revocation list.",
        PackageVerdict.SignatureMissing => "Do not run it. An unsigned package has no verifiable origin.",
        PackageVerdict.SignatureMalformed => "Do not run it. The signature block cannot be read, which is not the same as a valid one.",
        PackageVerdict.AlgorithmUnsupported => "Use a build that supports the algorithm this package was signed with.",
        PackageVerdict.Expired => "Do not run it. Ask the publisher for a current signature.",
        _ => "Investigate before running anything."
    };
}

/// <summary>A publisher whose signing key this machine accepts.</summary>
public sealed record TrustedPublisher(
    string PublisherId,
    string PublicKeyPem,
    DateTimeOffset TrustedSince,
    bool Revoked = false,
    string? RevocationReason = null)
{
    public bool IsUsable => !Revoked;
}

/// <summary>
/// Verifies signed operation packages with asymmetric signatures, against a local trust store.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this is not the HMAC used for licenses.</b> The edition key is a shared secret that ships inside every
/// binary, so it can prove a key was not edited after the fact but cannot prove who issued it - anyone holding
/// the binary can mint a valid one. That is adequate for a licence, where WinTune is the only party that cares.
/// It is not adequate for a signed runbook that arrives from a colleague or a vendor and gets run as
/// administrator: verifying that needs a signature whose private key is not present here, so a third party can
/// check it. This uses ECDSA P-256, which is in the base class library, so nothing new is required at runtime.
/// </para>
/// <para>
/// Verification is separated from execution on purpose. A verified package says "this is what the publisher
/// signed", never "this is safe to run" - a correctly signed package can still request something destructive. The
/// approval policy and the operation engine remain the things that decide whether anything happens.
/// </para>
/// </remarks>
public sealed class PackageTrustService
{
    private const string CanonicalSuffix = ".wtpkg";
    private const string TrustStoreKind = "trusted-publishers";

    // Case-insensitive because packages are authored by other tools, not only by us. Accepting one property-name
    // convention would mean a package signed and serialised by a differently-configured publisher fails to load
    // and is reported as a malformed signature - which looks like tampering and is not.
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _storeFile;
    private readonly string _packagesDirectory;
    private readonly JsonlLogger _logger;

    public PackageTrustService(string appDataRoot, JsonlLogger logger)
    {
        _logger = logger;
        _storeFile = Path.Combine(appDataRoot, "trusted-publishers.json");
        _packagesDirectory = Path.Combine(appDataRoot, "packages");
    }

    public string TrustStoreFile => _storeFile;

    /// <summary>Where packages are dropped for verification. Fixed, so no caller can redirect it.</summary>
    public string PackagesDirectory => _packagesDirectory;

    // --- Trust store --------------------------------------------------------

    /// <summary>Reads the trust store. A corrupt store is reported rather than silently treated as empty.</summary>
    /// <remarks>
    /// An unreadable trust store matters more than an empty one. Empty means "nothing is trusted yet"; unreadable
    /// means "the list of publishers you trust cannot be established", and treating that as empty would silently
    /// downgrade the machine's security posture.
    /// </remarks>
    public (IReadOnlyList<TrustedPublisher> Publishers, bool ReadFailed) ReadStore()
    {
        // A trust store that cannot be read must not be treated as empty: "nothing is trusted" and "we could not
        // find out what you trust" lead to different decisions about a package that is about to run.
        var read = JsonStore.ReadList<TrustedPublisher>(_storeFile, TrustStoreKind);
        return (read.Value ?? [], read.ReadFailed);
    }

    /// <summary>Adds or replaces a publisher. The key is validated as a usable P-256 public key first.</summary>
    public OperationResult Trust(string publisherId, string publicKeyPem, OperationContext ctx)
    {
        if (string.IsNullOrWhiteSpace(publisherId))
        {
            return ctx.Complete(OperationResultKind.Failed, "A publisher id is required.");
        }

        try
        {
            using var key = ReadPublicKey(publicKeyPem);
            if (key is null)
            {
                ctx.Log(DiagnosticSeverity.Warning, "That is not a usable ECDSA P-256 public key.");
                return ctx.Complete(OperationResultKind.Failed, "The key could not be read as an ECDSA P-256 public key.");
            }
        }
        catch (CryptographicException ex)
        {
            _logger.Error("Trust store key rejected", ex, new { publisherId });
            return ctx.Complete(OperationResultKind.Failed, $"The key was rejected: {ex.Message}");
        }

        var (publishers, _) = ReadStore();
        var updated = publishers.Where(p => !string.Equals(p.PublisherId, publisherId, StringComparison.OrdinalIgnoreCase)).ToList();
        updated.Add(new TrustedPublisher(publisherId, publicKeyPem.Trim(), DateTimeOffset.UtcNow));

        WriteStore(updated);
        ctx.Log(DiagnosticSeverity.Success, $"Publisher {publisherId} is now trusted.");
        return ctx.Complete(OperationResultKind.Completed, $"Publisher {publisherId} is now trusted.");
    }

    /// <summary>Marks a publisher revoked. A revoked key stays in the store so the reason remains readable.</summary>
    public OperationResult Revoke(string publisherId, string reason, OperationContext ctx)
    {
        var (publishers, failed) = ReadStore();
        if (failed)
        {
            ctx.Log(DiagnosticSeverity.Error, "The trust store could not be read, so nothing was changed.");
            return ctx.Complete(OperationResultKind.Failed, "The trust store could not be read, so nothing was changed.");
        }

        var index = publishers.ToList().FindIndex(p => string.Equals(p.PublisherId, publisherId, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return ctx.Complete(OperationResultKind.Failed, $"No publisher called {publisherId} is in the trust store.");
        }

        var list = publishers.ToList();
        list[index] = list[index] with { Revoked = true, RevocationReason = reason };
        WriteStore(list);

        ctx.Log(DiagnosticSeverity.Warning, $"Publisher {publisherId} is revoked: {reason}");
        return ctx.Complete(OperationResultKind.Completed, $"Publisher {publisherId} is revoked.");
    }

    private void WriteStore(List<TrustedPublisher> publishers)
    {
        // Atomic. A truncated trust store would silently untrust every publisher, and revoking a key is exactly
        // the file a technician may be rewriting while something goes wrong.
        JsonStore.WriteList(_storeFile, publishers, TrustStoreKind);
        JsonStore.ClearBackup(_storeFile);
    }

    // --- Verification -------------------------------------------------------

    /// <summary>Checks a signed package. Reads it; never executes it.</summary>
    public PackageCheck VerifyFile(string packagePath, CancellationToken ct = default)
    {
        if (!File.Exists(packagePath))
        {
            return new PackageCheck(Path.GetFileNameWithoutExtension(packagePath), PackageVerdict.SignatureMissing, "", "No such file.", false);
        }

        var text = File.ReadAllText(packagePath);
        var package = JsonSerializer.Deserialize<SignedPackage>(text, Json);
        if (package is null)
        {
            return new PackageCheck(Path.GetFileNameWithoutExtension(packagePath), PackageVerdict.SignatureMalformed, "", "The package could not be read.", false);
        }

        return Verify(package);
    }

    /// <summary>Checks a signed package against the local trust store.</summary>
    public PackageCheck Verify(SignedPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);

        if (string.IsNullOrWhiteSpace(package.Signature))
        {
            return Fail(package, PackageVerdict.SignatureMissing, "The package carries no signature.");
        }
        if (!string.Equals(package.Algorithm, SignatureAlgorithm, StringComparison.Ordinal))
        {
            return Fail(package, PackageVerdict.AlgorithmUnsupported, $"Algorithm '{package.Algorithm}' is not supported.");
        }

        var (publishers, storeFailed) = ReadStore();
        if (storeFailed)
        {
            // Refusing here is deliberate. With an unreadable trust store, "no matching publisher" and "we could not
            // read who you trust" look identical, and only one of them means the package is untrusted.
            return Fail(package, PackageVerdict.UnknownPublisher, "The trust store could not be read, so no publisher can be verified.");
        }

        var publisher = publishers.FirstOrDefault(p =>
            string.Equals(p.PublisherId, package.PublisherId, StringComparison.OrdinalIgnoreCase));
        if (publisher is null)
        {
            return Fail(package, PackageVerdict.UnknownPublisher, $"'{package.PublisherId}' is not in the trust store.");
        }
        if (!publisher.IsUsable)
        {
            return Fail(package, PackageVerdict.RevokedPublisher,
                $"'{package.PublisherId}' is revoked: {publisher.RevocationReason ?? "no reason recorded"}.");
        }

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(package.Signature);
        }
        catch (FormatException)
        {
            return Fail(package, PackageVerdict.SignatureMalformed, "The signature is not valid base64.");
        }

        if (package.ExpiresUtc is { } expires && DateTimeOffset.UtcNow > expires)
        {
            return Fail(package, PackageVerdict.Expired, $"The signature expired at {expires:u}.");
        }

        byte[] payloadHash;
        try
        {
            payloadHash = Convert.FromBase64String(package.PayloadHash);
        }
        catch (FormatException)
        {
            return Fail(package, PackageVerdict.SignatureMalformed, "The payload hash is not valid base64.");
        }

        // The signed bytes are the declared payload hash. Verifying the signature against the hash rather than the
        // payload means the payload cannot be swapped for one with a colliding claim, and the hash comparison below
        // is what ties the two together.
        var actualHash = SHA256.HashData(Encoding.UTF8.GetBytes(package.Payload ?? ""));
        if (!CryptographicOperations.FixedTimeEquals(actualHash, payloadHash))
        {
            return Fail(package, PackageVerdict.PayloadAltered, "The payload has been changed since it was signed.");
        }

        try
        {
            using var key = ReadPublicKey(publisher.PublicKeyPem);
            if (key is null) return Fail(package, PackageVerdict.SignatureInvalid, "The trusted key could not be read.");

            var ok = key.VerifyData(payloadHash, signature, HashAlgorithmName.SHA256);
            return ok
                ? new PackageCheck(package.PackageId, PackageVerdict.Accepted, package.PublisherId,
                    $"Signed by {package.PublisherId} at {package.SignedUtc:u}.", true)
                : Fail(package, PackageVerdict.SignatureInvalid, "The signature does not match this payload.");
        }
        catch (CryptographicException ex)
        {
            _logger.Error("Package signature check threw", ex, new { packageId = package.PackageId });
            return Fail(package, PackageVerdict.SignatureInvalid, $"The signature could not be checked: {ex.Message}");
        }
    }

    /// <summary>The one algorithm this build verifies. Named in the package rather than assumed.</summary>
    public const string SignatureAlgorithm = "ecdsa-p256-sha256";

    /// <summary>
    /// Verifies every package in the local packages directory and reports each verdict.
    /// </summary>
    /// <remarks>
    /// The directory is fixed rather than supplied by the caller. A verification operation that accepted a path
    /// from a command line would be resolving a user-supplied string to something that gets privileged later, and
    /// that is the shape this product refuses to grow. Packages are dropped into one known place and everything
    /// there is checked, which also means a package cannot be hidden by choosing not to point at it.
    /// </remarks>
    public async Task<OperationResult> VerifyAllAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var directory = PackagesDirectory;
        if (!Directory.Exists(directory))
        {
            ctx.Log(DiagnosticSeverity.Info, $"No package directory at {directory} yet.");
            return ctx.Complete(OperationResultKind.Information, "There are no packages to verify.");
        }

        var files = Directory.GetFiles(directory, "*" + CanonicalSuffix, SearchOption.TopDirectoryOnly);
        if (files.Length == 0)
        {
            ctx.Log(DiagnosticSeverity.Info, $"No {CanonicalSuffix} packages in {directory}.");
            return ctx.Complete(OperationResultKind.Information, "There are no packages to verify.");
        }

        var checks = new List<PackageCheck>();
        foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            checks.Add(VerifyFile(file, ct));
        }

        foreach (var check in checks)
        {
            ctx.Log(check.Accepted ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning,
                $"{check.PackageId}: {check.StateLabel}");
        }

        var refused = checks.Where(c => !c.Accepted).ToList();
        foreach (var check in refused)
        {
            ctx.Find(DiagnosticSeverity.Error, $"Package refused: {check.PackageId} - {check.StateLabel}",
                check.Detail ?? "", check.NextAction);
        }

        var accepted = checks.Count - refused.Count;
        var summary = refused.Count == 0
            ? $"{accepted} package(s) verified; every signature matched a trusted publisher."
            : $"{accepted} of {checks.Count} package(s) verified. {refused.Count} refused: "
              + string.Join("; ", refused.Select(c => $"{c.PackageId} ({c.StateLabel})"));

        // Acceptance is a statement about provenance, never about safety. A correctly signed package can still ask
        // for something destructive, so nothing here reports the packages as cleared to run.
        ctx.Log(DiagnosticSeverity.Info,
            "A valid signature means the package is the one its publisher signed. It does not mean the operations inside it are safe to run.");

        return ctx.Complete(refused.Count == 0 ? OperationResultKind.Information : OperationResultKind.UserActionRequired, summary);
    }

    /// <summary>Reports the trust store, including revoked publishers and why.</summary>
    public Task<OperationResult> ListPublishersAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var (publishers, failed) = ReadStore();

        if (failed)
        {
            ctx.Log(DiagnosticSeverity.Error, "The trust store could not be read, so the list below is not what this machine trusts.");
            return Task.FromResult(ctx.Complete(OperationResultKind.Failed, "The trust store could not be read."));
        }

        if (publishers.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Info, "No publishers are trusted on this machine.");
            return Task.FromResult(ctx.Complete(OperationResultKind.Information, "No publishers are trusted on this machine."));
        }

        foreach (var publisher in publishers)
        {
            ctx.Log(publisher.IsUsable ? DiagnosticSeverity.Success : DiagnosticSeverity.Warning,
                publisher.IsUsable
                    ? $"{publisher.PublisherId}: trusted since {publisher.TrustedSince.ToLocalTime():yyyy-MM-dd}"
                    : $"{publisher.PublisherId}: REVOKED - {publisher.RevocationReason ?? "no reason recorded"}");
        }

        var usable = publishers.Count(p => p.IsUsable);
        var revoked = publishers.Count - usable;
        var summary = revoked == 0
            ? $"{usable} trusted publisher(s), none revoked."
            : $"{usable} trusted, {revoked} revoked out of {publishers.Count}.";

        return Task.FromResult(ctx.Complete(OperationResultKind.Information, summary));
    }

    private PackageCheck Fail(SignedPackage package, PackageVerdict verdict, string detail) =>
        new(package.PackageId, verdict, package.PublisherId, detail, false);

    private static ECDsa? ReadPublicKey(string pem)
    {
        if (string.IsNullOrWhiteSpace(pem)) return null;

        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(StripPem(pem)), out _);
            return key;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            key.Dispose();
            return null;
        }
    }

    internal static string StripPem(string pem)
    {
        var lines = pem.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith("-----", StringComparison.Ordinal));
        return string.Concat(lines);
    }
}

/// <summary>The on-disk shape of a signed operation package.</summary>
public sealed record SignedPackage(
    string PackageId,
    string PublisherId,
    string Algorithm,
    string Payload,
    string PayloadHash,
    string Signature,
    DateTimeOffset SignedUtc,
    DateTimeOffset? ExpiresUtc = null)
{
    /// <summary>True when the payload names at least one catalog operation, so verification is worth doing.</summary>
    public bool IsExecutable => !string.IsNullOrWhiteSpace(Payload);
}

/// <summary>
/// Signs packages with a private key. Test-only and authoring-side: the private key must never ship in the app,
/// which is the whole reason verification uses a different code path.
/// </summary>
public sealed class PackageSigner : IDisposable
{
    private readonly ECDsa _key;

    public PackageSigner(ECDsa key) => _key = key;

    public string PublicKeyPem => _key.ExportSubjectPublicKeyInfoPem();

    /// <summary>Signs a payload, returning a package ready to be written out.</summary>
    public SignedPackage Sign(string packageId, string publisherId, string payload, DateTimeOffset? expiresUtc = null)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload ?? ""));
        return new SignedPackage(
            packageId, publisherId, PackageTrustService.SignatureAlgorithm, payload ?? "",
            Convert.ToBase64String(hash),
            Convert.ToBase64String(_key.SignData(hash, HashAlgorithmName.SHA256)),
            DateTimeOffset.UtcNow, expiresUtc);
    }

    public void Dispose() => _key.Dispose();
}