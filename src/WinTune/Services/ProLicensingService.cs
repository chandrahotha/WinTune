using System.Security.Cryptography;
using System.Text;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>The parsed, verified contents of a license key.</summary>
public sealed record LicenseStatus(
    ProTier Tier,
    string? Licensee,
    string? Subject,
    DateTimeOffset? IssuedUtc,
    DateTimeOffset? ExpiresUtc,
    int Seats,
    bool Valid,
    string Reason)
{
    public bool IsExpired => ExpiresUtc.HasValue && ExpiresUtc.Value <= DateTimeOffset.UtcNow;

    public string TierLabel => TierRanking.Label(Tier);

    public string ExpiresLabel => ExpiresUtc.HasValue
        ? ExpiresUtc.Value.ToString("yyyy-MM-dd")
        : "No expiry";

    /// <summary>True for a paid licence, as opposed to the default Community state.</summary>
    public bool IsPaid => Tier > ProTier.Community;

    /// <summary>Human-readable summary, used by the cockpit, the CLI and the license file itself.</summary>
    public string Summary => Valid
        ? $"{TierLabel} active{(string.IsNullOrWhiteSpace(Licensee) ? "" : $" for {Licensee}")}. Expires: {ExpiresLabel}."
        : $"WinTune Community. {Reason}";
}

/// <summary>
/// Offline license verification for the paid editions.
/// </summary>
/// <remarks>
/// The product ships as one binary. Community operations are present in every copy and never gated; the
/// Pro, Technician and Enterprise paths are unlocked at run time by a key verified here, locally.
/// <para>
/// <b>Security posture, stated plainly.</b> This is tamper-resistance, not tamper-proofing. The signing secret
/// ships inside the assembly, so someone willing to patch the binary can bypass the gate. That is the
/// deliberate cost of having no activation server: it keeps the product fully functional on an air-gapped
/// machine, keeps "no account" and "no cloud" true, and means no vendor can switch a customer off.
/// <para>
/// The consequence for the design is that the promises which matter are not left to this check. The safety
/// model, the base operations, the report formats, offline operation and zero telemetry are enforced in code
/// paths that never call <see cref="IsUnlocked"/>, and tests assert that, so putting one behind the gate would
/// fail the build rather than ship quietly.
/// <para>
/// Report signing deliberately uses the same primitive. That is honest for tamper-evidence against casual
/// edits, and it is <b>not</b> suitable for third-party attestation, which needs an asymmetric key where the
/// verifier holds only a public half. Anything requiring that is a Technician+ concern and must not be
/// documented as verifiable by a customer's own tooling.
/// </para>
/// </remarks>
public sealed class ProLicensingService
{
    internal const string KeyPrefix = "WT1-";
    internal const int MaxKeyLength = 4096;

    /// <summary>Key payload version. Bumped only if the payload shape changes incompatibly.</summary>
    internal const string PayloadVersion = "LIC1";

    private readonly JsonlLogger _logger;
    private readonly string _keyPath;

    public ProLicensingService(JsonlLogger logger, string appDataRoot)
    {
        _logger = logger;
        _keyPath = Path.Combine(appDataRoot, "license.key");
    }

    public string KeyPath => _keyPath;

    /// <summary>
    /// The shared secret this build signs and verifies with. Derived from a fixed application secret so the
    /// value is stable across processes and machines for the same build.
    /// </summary>
    internal static byte[] SigningSecret => Encoding.UTF8.GetBytes("WinTune.Edition.v1::chandrahotha::digi-tracks");

    /// <summary>
    /// Builds a signed license key. Issuing is an offline administrative action.
    /// </summary>
    /// <remarks>
    /// This is public because key generation is a legitimate part of the product's own tooling and the plan
    /// requires the edition set to be well defined. It is a deliberate trade-off: a build that can mint its own
    /// keys can also mint keys for any other copy of that build. The alternative is moving key issuance to a
    /// separate tool, which is the right call before Technician or Enterprise sales and is recorded as a
    /// follow-up rather than pretended away here.
    /// </remarks>
    public static string CreateKey(
        ProTier tier,
        string licensee,
        DateTimeOffset? expiresUtc = null,
        int seats = 1,
        string? subject = null)
    {
        if (tier < ProTier.Pro)
            throw new ArgumentOutOfRangeException(nameof(tier), "A paid license can only be issued for Pro, Technician or Enterprise.");
        if (seats < 1) throw new ArgumentOutOfRangeException(nameof(seats), "A license needs at least one seat.");
        if (string.IsNullOrWhiteSpace(licensee))
            throw new ArgumentException("A licensee name is required.", nameof(licensee));
        if (subject is not null && subject.Length > 256)
            throw new ArgumentException("The subject is limited to 256 characters.", nameof(subject));

        var body = BuildBody(tier, licensee.Trim(), expiresUtc, seats, subject?.Trim());
        return KeyPrefix + PayloadVersion + Base64UrlEncode(Encoding.UTF8.GetBytes(body)) + "." + Base64UrlEncode(Sign(body));
    }

    private static string BuildBody(ProTier tier, string licensee, DateTimeOffset? expiresUtc, int seats, string? subject) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            tier = tier.ToString(),
            licensee,
            subject,
            issuedUtc = DateTimeOffset.UtcNow.ToString("O"),
            expiresUtc = expiresUtc?.ToString("O"),
            seats
        });

    /// <summary>Writes a key to the local key file, replacing any existing key.</summary>
    public OperationResult Install(string key)
    {
        var status = Verify(key);
        if (!status.Valid)
        {
            _logger.Warn("Rejected license key during install", new { reason = status.Reason });
            return Result("Install License Key", OperationResultKind.Failed,
                $"The license key was rejected: {status.Reason}",
                "Paste the key exactly as issued, including the WT1- prefix.");
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_keyPath)!);
            File.WriteAllText(_keyPath, key.Trim());
            _logger.Info("License key installed", new { tier = status.Tier.ToString(), licensee = status.Licensee, seats = status.Seats });
            return Result("Install License Key", OperationResultKind.Fixed,
                $"{status.TierLabel} activated for {status.Licensee ?? "this machine"} ({status.Seats} seat(s), expires {status.ExpiresLabel}).",
                "Verification is local. No network call was made and no account is involved.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Error("License key could not be written", ex, new { path = _keyPath });
            return Result("Install License Key", OperationResultKind.Failed,
                $"The license was valid but could not be saved: {ex.Message}",
                $"Check that {Path.GetDirectoryName(_keyPath)} is writable.");
        }
    }

    /// <summary>Removes the installed key, returning the machine to the Community edition.</summary>
    public OperationResult Uninstall()
    {
        try
        {
            if (File.Exists(_keyPath)) File.Delete(_keyPath);
            _logger.Info("License key removed");
            return Result("Remove License Key", OperationResultKind.Completed,
                "The license key was removed. WinTune is running as WinTune Community.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Error("License key could not be removed", ex, new { path = _keyPath });
            return Result("Remove License Key", OperationResultKind.Failed,
                $"The license key could not be removed: {ex.Message}", null);
        }
    }

    /// <summary>Reads and verifies the installed key, if any.</summary>
    public LicenseStatus Current()
    {
        try
        {
            if (!File.Exists(_keyPath)) return Community("No license key is installed, so WinTune Community is active.");
            return Verify(File.ReadAllText(_keyPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warn("License key could not be read", new { path = _keyPath, error = ex.Message });
            return Community($"The license key could not be read: {ex.Message}");
        }
    }

    /// <summary>Verifies a key string without touching disk.</summary>
    public LicenseStatus Verify(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return Community("No license key was supplied.");
        var trimmed = key.Trim();
        if (trimmed.Length > MaxKeyLength) return Community("The license key is implausibly long and was rejected.");
        if (!trimmed.StartsWith(KeyPrefix, StringComparison.Ordinal))
            return Community($"The license key does not start with '{KeyPrefix}'.");

        var payload = trimmed[KeyPrefix.Length..];
        var dot = payload.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == payload.Length - 1)
            return Community("The license key is malformed.");

        var header = payload[..dot];
        var signatureText = payload[(dot + 1)..];
        if (!header.StartsWith(PayloadVersion, StringComparison.Ordinal))
            return Community($"License key version '{header}' is not supported by this build.");

        if (!TryDecodeBase64Url(header[PayloadVersion.Length..], out var bodyBytes))
            return Community("The license key body is not valid base64url.");
        if (!TryDecodeBase64Url(signatureText, out var signatureBytes))
            return Community("The license key signature is not valid base64url.");

        var body = Encoding.UTF8.GetString(bodyBytes);
        if (!CryptographicOperations.FixedTimeEquals(Sign(body), signatureBytes))
        {
            _logger.Warn("License signature did not verify");
            return Community("The license key signature is invalid. It was not issued by this application, or it was edited after issue.");
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(body);
            var root = document.RootElement;
            var tierText = root.GetProperty("tier").GetString() ?? "";
            if (!Enum.TryParse<ProTier>(tierText, ignoreCase: true, out var tier) || tier < ProTier.Pro)
                return Community("The license key does not name a paid edition.");

            var licensee = ReadString(root, "licensee");
            var subject = ReadString(root, "subject");
            var issued = ReadDate(root, "issuedUtc");
            var expires = ReadDate(root, "expiresUtc");
            var seats = root.TryGetProperty("seats", out var seatProp) && seatProp.TryGetInt32(out var seatCount) && seatCount > 0 ? seatCount : 1;

            var status = new LicenseStatus(tier, licensee, subject, issued, expires, seats, Valid: true,
                Reason: "License signature verified locally.");
            return status.IsExpired
                ? new LicenseStatus(tier, licensee, subject, issued, expires, seats, Valid: false,
                    Reason: $"The license expired on {expires!.Value:yyyy-MM-dd}.")
                : status;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return Community("The license key contents could not be read.");
        }
    }

    /// <summary>
    /// The gate every paid code path calls.
    /// </summary>
    /// <remarks>
    /// Uses tier ordering, so an Enterprise key satisfies a Pro requirement. A Community key satisfies nothing
    /// above Community, which is what keeps the base operations outside this method entirely.
    /// </remarks>
    public bool IsUnlocked(ProTier required, out string message)
    {
        if (required <= ProTier.Community)
        {
            message = TierRanking.DescribeRequirement(ProTier.Community);
            return true;
        }
        var status = Current();
        if (!status.Valid)
        {
            message = $"{TierRanking.DescribeRequirement(required)} is needed for this. WinTune Community is active: {status.Reason}";
            return false;
        }
        if (!TierRanking.Satisfies(status.Tier, required))
        {
            message = $"This needs {TierRanking.Label(required)}. The installed license is {status.TierLabel}.";
            return false;
        }
        message = status.TierLabel;
        return true;
    }

    /// <summary>The installed tier, without forcing the caller to parse a status object.</summary>
    public ProTier CurrentTier() => Current().Tier;

    private static LicenseStatus Community(string reason) =>
        new(ProTier.Community, null, null, null, null, 0, Valid: false, Reason: reason);

    private static OperationResult Result(string name, OperationResultKind kind, string summary, string? recommendation = null) =>
        new($"LIC-{DateTime.Now:yyyyMMdd-HHmmss}", name, kind, summary,
            [new DiagnosticFinding("F-001", kind == OperationResultKind.Failed ? DiagnosticSeverity.Error : DiagnosticSeverity.Success,
                kind == OperationResultKind.Failed ? "License action failed" : "License action completed",
                summary, recommendation)],
            [], DateTimeOffset.Now, DateTimeOffset.Now);

    private static string? ReadString(System.Text.Json.JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString()
            : null;

    private static DateTimeOffset? ReadDate(System.Text.Json.JsonElement root, string name) =>
        root.TryGetProperty(name, out var value)
        && value.ValueKind != System.Text.Json.JsonValueKind.Null
        && value.TryGetDateTimeOffset(out var parsed)
            ? parsed
            : null;

    private static byte[] Sign(string body)
    {
        using var hmac = new HMACSHA256(SigningSecret);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(body));
    }

    private static string Base64UrlEncode(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryDecodeBase64Url(string value, out byte[] decoded)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - (padded.Length % 4)) % 4);
        try
        {
            decoded = Convert.FromBase64String(padded);
            return true;
        }
        catch (FormatException)
        {
            decoded = [];
            return false;
        }
    }
}
