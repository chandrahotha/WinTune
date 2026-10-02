using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WinTune.Services;

/// <summary>
/// Signs license keys. Separate from <see cref="ProLicensingService"/>, which only ever verifies.
/// </summary>
/// <remarks>
/// <para>
/// <b>Security posture, stated plainly.</b> The key format is HMAC-SHA256 over a JSON payload, verified against a
/// secret that is compiled into this assembly. That makes a key <i>tamper-evident</i>: editing the tier, the
/// expiry or the seat count invalidates the signature. It does <i>not</i> make it tamper-proof, because the
/// secret that verifies is the same secret that signs, and both are recoverable from the binary. Anyone who can
/// extract it can mint a key for any edition. This is not DRM and must never be described as such.
/// </para>
/// <para>
/// The fix is asymmetric signing: the product would carry only a public key, and issuance would happen in a
/// separate tool that holds the private key. <see cref="ProLicensingService"/> is already shaped for that — it
/// takes a signed payload and never needs to sign — so the change is confined to this type. It is recorded here
/// rather than in a comment that can be missed, because the moment this matters is the moment someone is about
/// to ship Technician or Enterprise licences.
/// </para>
/// <para>
/// This type is internal. The runtime verifier exposes no minting surface, so the shipped product's public API
/// cannot issue a licence for itself. That is a real reduction in blast radius even while the secret still
/// ships — and the reason it is internal is the only part of this that is fully within our control today.
/// </para>
/// </remarks>
internal static class LicenseKeyIssuer
{
    private const int MaxSubjectLength = 256;

    /// <summary>Builds a signed license key.</summary>
    /// <param name="tier">The edition being granted. Community cannot be issued — there is nothing to unlock.</param>
    /// <param name="licensee">Who the licence is for. Required.</param>
    /// <param name="expiresUtc">When it lapses, or null for perpetual.</param>
    /// <param name="seats">Licensed seats; at least one.</param>
    /// <param name="subject">An opaque reference, for example a purchase order.</param>
    /// <exception cref="ArgumentOutOfRangeException">The tier is Community or the seat count is below one.</exception>
    /// <exception cref="ArgumentException">The licensee is missing, or the subject is too long.</exception>
    internal static string CreateKey(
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
        if (subject is not null && subject.Length > MaxSubjectLength)
            throw new ArgumentException($"The subject is limited to {MaxSubjectLength} characters.", nameof(subject));

        var body = BuildBody(tier, licensee.Trim(), expiresUtc, seats, subject?.Trim());
        return ProLicensingService.KeyPrefix + ProLicensingService.PayloadVersion
            + Base64UrlEncode(Encoding.UTF8.GetBytes(body)) + "." + Base64UrlEncode(Sign(body));
    }

    /// <summary>
    /// Serialises the signed payload. Field names and the version header are part of the wire format, so they
    /// are written out explicitly rather than inferred.
    /// </summary>
    private static string BuildBody(ProTier tier, string licensee, DateTimeOffset? expiresUtc, int seats, string? subject) =>
        JsonSerializer.Serialize(new
        {
            tier = tier.ToString(),
            licensee,
            subject,
            issuedUtc = DateTimeOffset.UtcNow.ToString("O"),
            expiresUtc = expiresUtc?.ToString("O"),
            seats
        });

    private static byte[] Sign(string body)
    {
        using var hmac = new HMACSHA256(ProLicensingService.SigningSecret);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(body));
    }

    private static string Base64UrlEncode(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
