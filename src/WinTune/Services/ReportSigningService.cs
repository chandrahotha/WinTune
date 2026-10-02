using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>One file covered by a signed bundle manifest.</summary>
public sealed record SignedFileEntry(string Name, long Bytes, string Sha256);

/// <summary>
/// The manifest written next to a signed report bundle.
/// </summary>
/// <remarks>
/// Contains a SHA-256 per file and an HMAC over the whole manifest. The hashes prove the files have not
/// changed since signing; the HMAC proves the manifest itself was produced by WinTune and has not been edited.
/// Verification is entirely local, so a bundle stays verifiable on a machine with no network.
/// </remarks>
public sealed record ReportManifest(
    DateTimeOffset SignedUtc,
    string Machine,
    string OperationId,
    IReadOnlyList<SignedFileEntry> Files,
    string ManifestSha256,
    string Hmac);

/// <summary>
/// Creates and verifies tamper-evident report bundles.
/// </summary>
/// <remarks>
/// This is tamper evidence, not non-repudiation: the signing key lives in the application, so anyone who can
/// run WinTune can also produce a bundle. It stops accidental or casual edits to an exported report set, and it
/// gives a reviewer a single command that says whether a report changed after it left the machine. It does not
/// stop a determined attacker, who would need to patch the binary — the same documented limit as the license
/// gate.
/// </remarks>
public sealed class ReportSigningService
{
    private readonly JsonlLogger _logger;

    public ReportSigningService(JsonlLogger logger) => _logger = logger;

    /// <summary>Signs the given files into a manifest written as <c>report-manifest.json</c> beside them.</summary>
    public OperationResult Sign(IReadOnlyList<string> filePaths, string operationId, CancellationToken ct = default)
    {
        var ctx = new OperationContext("Sign report bundle", _logger);
        if (filePaths.Count == 0)
        {
            ctx.Find(DiagnosticSeverity.Error, "Nothing to sign", "No report files were supplied.");
            return ctx.Complete(OperationResultKind.Failed, "No report files were supplied to sign.");
        }

        var entries = new List<SignedFileEntry>();
        var missing = new List<string>();
        foreach (var path in filePaths)
        {
            if (ct.IsCancellationRequested) return ctx.Complete(OperationResultKind.Failed, "Signing was cancelled.");
            if (!File.Exists(path)) { missing.Add(path); continue; }
            try
            {
                using var stream = File.OpenRead(path);
                var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                entries.Add(new SignedFileEntry(Path.GetFileName(path), new FileInfo(path).Length, hash));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.Warn("Report file could not be hashed", new { path, error = ex.Message });
                missing.Add(path);
            }
        }

        if (entries.Count == 0)
        {
            ctx.Find(DiagnosticSeverity.Error, "Nothing to sign", "None of the supplied files could be read.");
            return ctx.Complete(OperationResultKind.Failed, "None of the supplied files could be read, so nothing was signed.");
        }

        var directory = Path.GetDirectoryName(filePaths[0]) ?? ".";
        var manifestPath = Path.Combine(directory, "report-manifest.json");
        var unsigned = new
        {
            signedUtc = DateTimeOffset.Now,
            machine = Environment.MachineName,
            operationId,
            files = entries
        };
        var manifestBody = JsonSerializer.Serialize(unsigned, new JsonSerializerOptions { WriteIndented = true });
        var manifest = new ReportManifest(
            unsigned.signedUtc,
            unsigned.machine,
            operationId,
            entries,
            HashText(manifestBody),
            SignHmac(manifestBody));

        try
        {
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ctx.Find(DiagnosticSeverity.Error, "Manifest not written", ex.Message);
            return ctx.Complete(OperationResultKind.Failed, $"The manifest could not be written: {ex.Message}");
        }

        if (missing.Count > 0)
            ctx.Log(DiagnosticSeverity.Warning, $"{missing.Count} file(s) could not be read and are not covered by the manifest: {string.Join(", ", missing.Select(Path.GetFileName))}");

        ctx.Find(DiagnosticSeverity.Success, "Bundle signed",
            $"{entries.Count} file(s) covered by {manifestPath}. Manifest SHA-256 {manifest.ManifestSha256[..16]}...");
        return ctx.Complete(OperationResultKind.Completed, $"Signed {entries.Count} report file(s).");
    }

    /// <summary>Verifies a manifest against the files beside it. Every problem is reported, not just the first.</summary>
    public OperationResult Verify(string manifestPath)
    {
        var ctx = new OperationContext("Verify report bundle", _logger);
        ReportManifest? manifest = null;
        try
        {
            if (!File.Exists(manifestPath))
            {
                ctx.Find(DiagnosticSeverity.Error, "No manifest", $"No manifest was found at {manifestPath}.");
                return ctx.Complete(OperationResultKind.Failed, "No manifest was found to verify.");
            }
            manifest = JsonSerializer.Deserialize<ReportManifest>(File.ReadAllText(manifestPath));
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            ctx.Find(DiagnosticSeverity.Error, "Manifest unreadable", ex.Message);
            return ctx.Complete(OperationResultKind.Failed, $"The manifest could not be read: {ex.Message}");
        }

        if (manifest is null)
        {
            ctx.Find(DiagnosticSeverity.Error, "Manifest empty", "The manifest file contained no content.");
            return ctx.Complete(OperationResultKind.Failed, "The manifest was empty.");
        }

        var directory = Path.GetDirectoryName(manifestPath) ?? ".";
        var altered = new List<string>();
        var absent = new List<string>();
        foreach (var entry in manifest.Files)
        {
            var path = Path.Combine(directory, entry.Name);
            if (!File.Exists(path)) { absent.Add(entry.Name); continue; }
            try
            {
                using var stream = File.OpenRead(path);
                var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                if (!string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase)) altered.Add(entry.Name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                absent.Add(entry.Name);
            }
        }

        // The HMAC covers the manifest body, so recomputing it from the manifest's own fields detects a
        // hand-edited entry list even when every file hash still matches.
        var recomputed = ManifestBody(manifest);
        var hmacValid = string.Equals(SignHmac(recomputed), manifest.Hmac, StringComparison.Ordinal);
        var hashValid = string.Equals(HashText(recomputed), manifest.ManifestSha256, StringComparison.OrdinalIgnoreCase);

        if (altered.Count > 0)
            ctx.Find(DiagnosticSeverity.Error, "Files changed after signing", string.Join(", ", altered), "The bundle was edited after WinTune signed it.");
        if (absent.Count > 0)
            ctx.Find(DiagnosticSeverity.Warning, "Files missing", string.Join(", ", absent));
        if (!hmacValid)
            ctx.Find(DiagnosticSeverity.Error, "Manifest signature invalid", "The manifest was edited after it was signed, or it was not produced by this application.");
        if (!hashValid)
            ctx.Find(DiagnosticSeverity.Warning, "Manifest hash mismatch", "The recorded manifest digest does not match its contents.");

        var intact = altered.Count == 0 && absent.Count == 0 && hmacValid && hashValid;
        var summary = intact
            ? $"Bundle verified: {manifest.Files.Count} file(s) unchanged since {manifest.SignedUtc:yyyy-MM-dd HH:mm:ss}."
            : $"Bundle verification failed: {altered.Count} altered, {absent.Count} missing, manifest signature {(hmacValid ? "valid" : "invalid")}.";
        ctx.Find(intact ? DiagnosticSeverity.Success : DiagnosticSeverity.Error, intact ? "Bundle intact" : "Bundle not intact", summary);
        return ctx.Complete(intact ? OperationResultKind.Completed : OperationResultKind.Failed, summary);
    }

    internal static string ManifestBody(ReportManifest manifest) =>
        JsonSerializer.Serialize(new
        {
            signedUtc = manifest.SignedUtc,
            machine = manifest.Machine,
            operationId = manifest.OperationId,
            files = manifest.Files
        }, new JsonSerializerOptions { WriteIndented = true });

    internal static string HashText(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    internal static string SignHmac(string body)
    {
        using var hmac = new HMACSHA256(ProLicensingService.SigningSecret);
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
    }
}