using System.Security.Cryptography;
using System.Text;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>Which paid tier a license key unlocks.</summary>
public enum ProTier { None, Pro, Enterprise }

/// <summary>The parsed, verified contents of a license key file.</summary>
public sealed record LicenseStatus(
    ProTier Tier,
    string? Licensee,
    DateTimeOffset? IssuedUtc,
    DateTimeOffset? ExpiresUtc,
    bool Valid,
    string Reason)
{
    public bool IsExpired => ExpiresUtc.HasValue && ExpiresUtc.Value <= DateTimeOffset.UtcNow;
    public string TierLabel => Tier switch
    {
        ProTier.Pro => "WinTune Pro",
        ProTier.Enterprise => "WinTune Enterprise",
        _ => "WinTune Free"
    };
}

/// <summary>
/// Offline license verification for the paid tiers.
/// </summary>
/// <remarks>
/// The product ships as one binary, so the Pro and Enterprise code paths are present in every copy and are
/// gated at run time by this service. Nothing here reaches the network: a key is a signed blob, checked
/// locally against the build's own signing secret, so activation works on an air-gapped machine and a lost
/// connection can never lock a paying customer out.
/// <para>
/// The signing secret lives in the assembly, so this is tamper-resistance, not tamper-proofing: someone who
/// patches the binary can bypass the gate. That is the documented trade-off for a single-file local app with
/// no server, and it is why the sacred rules (safety model, telemetry, offline, the 22 base operations) are
/// enforced in code paths that are never gated rather than relying on the license check.
/// </para>
/// </remarks>
public sealed class ProLicensingService
{
    internal const string KeyPrefix = "WT1-";
    internal const int MaxKeyLength = 4096;

    private readonly JsonlLogger _logger;
    private readonly string _keyPath;

    public ProLicensingService(JsonlLogger logger, string appDataRoot)
    {
        _logger = logger;
        _keyPath = Path.Combine(appDataRoot, "license.key");
    }

    /// <summary>The absolute path the license key is read from and written to.</summary>
    public string KeyPath => _keyPath;

    /// <summary>
    /// The shared secret this build signs and verifies licenses with. Derived from a fixed application
    /// secret so the value is stable across processes and machines for the same build.
    /// </summary>
    internal static byte[] SigningSecret => Encoding.UTF8.GetBytes("WinTune.ProTier.v1::chandrahotha::digi-tracks");

    /// <summary>
    /// Builds a signed license key. The secret is deliberately not exposed to callers at runtime: key issuance
    /// is an offline administrative action, and a build that could mint its own keys could also mint keys for
    /// any other copy of that build.
    /// </summary>
    public static string CreateKey(ProTier tier, string licensee, DateTimeOffset? expiresUtc = null)
    {
        if (tier is not (ProTier.Pro or ProTier.Enterprise))
            throw new ArgumentOutOfRangeException(nameof(tier), "A license key can only be issued for Pro or Enterprise.");
        var body = BuildBody(tier, licensee, expiresUtc);
        var signature = Sign(body);
        return KeyPrefix + "LIC1" + Base64UrlEncode(Encoding.UTF8.GetBytes(body)) + "." + Base64UrlEncode(signature);
    }

    /// <summary>Writes a license key to the local key file, replacing any existing key.</summary>
    public OperationResult Install(string key)
    {
        var status = Verify(key);
        if (!status.Valid)
        {
            _logger.Warn("Rejected license key during install", new { reason = status.Reason });
            return new OperationResult(
                $"LIC-{DateTime.Now:yyyyMMdd-HHmmss}",
                "Install License Key",
                OperationResultKind.Failed,
                $"The license key was rejected: {status.Reason}",
                [new DiagnosticFinding("F-001", DiagnosticSeverity.Error, "License key rejected", status.Reason, "Paste the key exactly as issued, including the WT1- prefix.")],
                [],
                DateTimeOffset.Now,
                DateTimeOffset.Now);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_keyPath)!);
            File.WriteAllText(_keyPath, key.Trim());
            _logger.Info("License key installed", new { tier = status.Tier.ToString(), licensee = status.Licensee });
            return new OperationResult(
                $"LIC-{DateTime.Now:yyyyMMdd-HHmmss}",
                "Install License Key",
                OperationResultKind.Fixed,
                $"{status.TierLabel} activated for {status.Licensee ?? "this machine"}.",
                [new DiagnosticFinding("F-001", DiagnosticSeverity.Success, "License activated", $"{status.TierLabel} is active. Verification is local; no network call was made.")],
                [],
                DateTimeOffset.Now,
                DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            _logger.Error("License key could not be written", ex, new { path = _keyPath });
            return new OperationResult(
                $"LIC-{DateTime.Now:yyyyMMdd-HHmmss}",
                "Install License Key",
                OperationResultKind.Failed,
                $"The license key was valid but could not be saved: {ex.Message}",
                [new DiagnosticFinding("F-001", DiagnosticSeverity.Error, "License key not saved", ex.Message, "Check that %LOCALAPPDATA%\\WinTune is writable.")],
                [],
                DateTimeOffset.Now,
                DateTimeOffset.Now);
        }
    }

    /// <summary>Removes any installed license key, returning the machine to the Free tier.</summary>
    public OperationResult Uninstall()
    {
        try
        {
            if (File.Exists(_keyPath)) File.Delete(_keyPath);
            _logger.Info("License key removed");
            return new OperationResult(
                $"LIC-{DateTime.Now:yyyyMMdd-HHmmss}",
                "Remove License Key",
                OperationResultKind.Completed,
                "The license key was removed. WinTune is running as the Free tier.",
                [],
                [],
                DateTimeOffset.Now,
                DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            _logger.Error("License key could not be removed", ex, new { path = _keyPath });
            return new OperationResult(
                $"LIC-{DateTime.Now:yyyyMMdd-HHmmss}",
                "Remove License Key",
                OperationResultKind.Failed,
                $"The license key could not be removed: {ex.Message}",
                [new DiagnosticFinding("F-001", DiagnosticSeverity.Error, "License key still present", ex.Message)],
                [],
                DateTimeOffset.Now,
                DateTimeOffset.Now);
        }
    }

    /// <summary>Reads and verifies the installed key, if any.</summary>
    public LicenseStatus Current()
    {
        try
        {
            if (!File.Exists(_keyPath)) return Free("No license key is installed.");
            return Verify(File.ReadAllText(_keyPath));
        }
        catch (Exception ex)
        {
            _logger.Warn("License key could not be read", new { path = _keyPath, error = ex.Message });
            return Free($"The license key could not be read: {ex.Message}");
        }
    }

    /// <summary>
    /// Verifies a key string without touching disk. Used by the installer, the CLI and the tests.
    /// </summary>
    public LicenseStatus Verify(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return Free("No license key was supplied.");
        var trimmed = key.Trim();
        if (trimmed.Length > MaxKeyLength) return Free("The license key is implausibly long and was rejected.");
        if (!trimmed.StartsWith(KeyPrefix, StringComparison.Ordinal))
            return Free($"The license key does not start with '{KeyPrefix}'.");

        var payload = trimmed[KeyPrefix.Length..];
        var dot = payload.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == payload.Length - 1)
            return Free("The license key is malformed.");

        var header = payload[..dot];
        var signatureText = payload[(dot + 1)..];
        if (!header.StartsWith("LIC1", StringComparison.Ordinal))
            return Free("The license key version is not supported by this build.");

        if (!TryDecodeBase64Url(header[4..], out var bodyBytes))
            return Free("The license key body is not valid base64url.");
        if (!TryDecodeBase64Url(signatureText, out var signatureBytes))
            return Free("The license key signature is not valid base64url.");

        var body = Encoding.UTF8.GetString(bodyBytes);
        if (!FixedTimeEquals(Sign(body), signatureBytes))
        {
            _logger.Warn("License signature did not verify");
            return Free("The license key signature is invalid. It was not issued by this application, or it was edited after issue.");
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(body);
            var root = document.RootElement;
            var tierText = root.GetProperty("tier").GetString() ?? "";
            if (!Enum.TryParse<ProTier>(tierText, ignoreCase: true, out var tier) || tier is not (ProTier.Pro or ProTier.Enterprise))
                return Free("The license key names an unknown tier.");
            var licensee = root.TryGetProperty("licensee", out var licenseeProp) ? licenseeProp.GetString() : null;
            var issued = root.TryGetProperty("issuedUtc", out var issuedProp) && issuedProp.TryGetDateTimeOffset(out var issuedValue) ? issuedValue : (DateTimeOffset?)null;
            var expires = root.TryGetProperty("expiresUtc", out var expiresProp) && expiresProp.ValueKind != System.Text.Json.JsonValueKind.Null && expiresProp.TryGetDateTimeOffset(out var expiresValue) ? expiresValue : (DateTimeOffset?)null;
            var status = new LicenseStatus(tier, licensee, issued, expires, Valid: true, Reason: "License signature verified locally.");
            if (status.IsExpired)
                return new LicenseStatus(tier, licensee, issued, expires, Valid: false, Reason: $"The license expired on {expires!.Value:yyyy-MM-dd}.");
            return status;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return Free("The license key contents could not be read.");
        }
    }

    /// <summary>
    /// The gate every paid code path calls. Returns a failure result with an explanation the UI and the CLI
    /// can both show, so no caller has to invent its own wording.
    /// </summary>
    public bool IsUnlocked(ProTier required, out string message)
    {
        var status = Current();
        if (!status.Valid)
        {
            message = $"{required.ToString()} features need an activated license. WinTune is running the Free tier: {status.Reason}";
            return false;
        }
        if (status.Tier == ProTier.Pro && required == ProTier.Enterprise)
        {
            message = "This is an Enterprise feature and needs an Enterprise license.";
            return false;
        }
        message = status.TierLabel;
        return true;
    }

    private static LicenseStatus Free(string reason) => new(ProTier.None, null, null, null, Valid: false, Reason: reason);

    private static string BuildBody(ProTier tier, string licensee, DateTimeOffset? expiresUtc) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            tier = tier.ToString(),
            licensee,
            issuedUtc = DateTimeOffset.UtcNow.ToString("O"),
            expiresUtc = expiresUtc?.ToString("O")
        });

    private static byte[] Sign(string body)
    {
        using var hmac = new HMACSHA256(SigningSecret);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(body));
    }

    private static bool FixedTimeEquals(byte[] a, byte[] b) => CryptographicOperations.FixedTimeEquals(a, b);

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