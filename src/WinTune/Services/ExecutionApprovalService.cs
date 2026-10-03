using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>What the approval policy says about one operation.</summary>
public enum ApprovalRequirement
{
    /// <summary>Ordinary preview consent applies. This is the default and the least surprising.</summary>
    PreviewOnly,
    /// <summary>A second, explicit approval bound to the exact preview must be granted before it runs.</summary>
    SecondApproval,
    /// <summary>Not permitted by this machine's policy at all.</summary>
    Prohibited
}

/// <summary>Who may run operations on this machine, recorded in the audit log.</summary>
/// <remarks>
/// A local technician tool has no accounts and no login, which is correct for this product - but an audit record
/// that says "an operation ran" and not who decided it is close to useless for the purpose. Identity here is a
/// self-declared name plus a public key fingerprint, so the record is attributable and the attribution is
/// checkable by whoever holds the private key. It is not authentication: nothing here stops anyone with access to
/// the machine from claiming a different name, and the documentation says so.
/// </remarks>
public sealed record TechnicianIdentity(
    string DisplayName,
    string PublicKeyFingerprint,
    DateTimeOffset DeclaredUtc)
{
    public string Summary => $"{DisplayName} (key {PublicKeyFingerprint})";
}

/// <summary>The machine's standing rules about what needs approval.</summary>
public sealed record ApprovalPolicy(
    IReadOnlyDictionary<string, ApprovalRequirement> Requirements,
    int GrantLifetimeMinutes,
    TechnicianIdentity? Identity)
{
    /// <summary>Never longer than this, whatever the policy file claims.</summary>
    /// <remarks>
    /// A long-lived approval token is a standing permission, and this product has no permission system to revoke
    /// it with. The clamp is deliberate: if the policy file is edited to say 30 days, the worst case is still a
    /// token that expires the same evening.
    /// </remarks>
    public const int MaxGrantLifetimeMinutes = 60;

    public int EffectiveGrantLifetimeMinutes => Math.Clamp(GrantLifetimeMinutes, 1, MaxGrantLifetimeMinutes);

    public ApprovalRequirement For(string operationId) =>
        Requirements.TryGetValue(operationId, out var requirement) ? requirement : ApprovalRequirement.PreviewOnly;
}

/// <summary>A granted, not-yet-used permission to run one exact preview of one operation.</summary>
public sealed record ApprovalGrant(
    string GrantId,
    string OperationId,
    string PreviewFingerprint,
    string GrantedBy,
    DateTimeOffset GrantedUtc,
    DateTimeOffset ExpiresUtc)
{
    public bool IsExpiredAt(DateTimeOffset now) => now > ExpiresUtc;

    public string Describe() =>
        $"Approval {GrantId} for {OperationId}, granted by {GrantedBy}, expires {ExpiresUtc.ToLocalTime():HH:mm:ss}.";
}

/// <summary>Why an approval was refused.</summary>
public enum ApprovalVerdict
{
    Granted,
    NotRequired,
    Prohibited,
    GrantUnknown,
    GrantExpired,
    GrantAlreadyUsed,
    GrantForAnotherOperation,
    PreviewChangedSinceApproval,
    NoIdentityDeclared,
    PolicyUnreadable
}

/// <summary>The result of asking whether an operation may proceed.</summary>
public sealed record ApprovalDecision(
    ApprovalVerdict Verdict,
    bool MayProceed,
    string? GrantId,
    string Explanation,
    string NextAction)
{
    public string StateLabel => Verdict switch
    {
        ApprovalVerdict.Granted => "Approved",
        ApprovalVerdict.NotRequired => "No second approval required",
        ApprovalVerdict.Prohibited => "Prohibited by policy",
        ApprovalVerdict.GrantUnknown => "Approval not recognised",
        ApprovalVerdict.GrantExpired => "Approval expired",
        ApprovalVerdict.GrantAlreadyUsed => "Approval already used",
        ApprovalVerdict.GrantForAnotherOperation => "Approval is for a different operation",
        ApprovalVerdict.PreviewChangedSinceApproval => "The preview changed since it was approved",
        ApprovalVerdict.NoIdentityDeclared => "No technician identity is declared",
        ApprovalVerdict.PolicyUnreadable => "Approval policy could not be read",
        _ => "Unknown"
    };
}

/// <summary>
/// A two-phase approval gate for operations this machine's policy requires extra consent for.
/// </summary>
/// <remarks>
/// <para>
/// <b>Two phases, not two clicks.</b> The preview is enumerated, then its fingerprint is what gets approved, then
/// the same fingerprint has to come back at execution time. Approving an operation by name would let the set of
/// paths shown and the set of paths acted on differ, which is the specific failure the operation contract already
/// closes for ordinary consent - this extends the same guarantee to the stronger consent.
/// </para>
/// <para>
/// <b>Grants are single-use and bound to a preview.</b> A grant that could be replayed would be a standing
/// permission, and there is no permission store here to revoke one.
/// </para>
/// <para>
/// <b>Fails closed.</b> An unreadable policy refuses operations that need approval rather than allowing them.
/// Treating a broken policy file as "no policy" would let a corrupt file quietly remove a safety control, which
/// is the failure mode with the worst combination of likelihood and consequence.
/// </para>
/// </remarks>
public sealed class ExecutionApprovalService
{
    private readonly string _policyFile;
    private readonly string _grantFile;
    private readonly JsonlLogger _logger;

    private const string PolicyKind = "approval-policy";
    private const string GrantKind = "approval-grants";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public ExecutionApprovalService(string appDataRoot, JsonlLogger logger)
    {
        _logger = logger;
        _policyFile = Path.Combine(appDataRoot, "approval-policy.json");
        _grantFile = Path.Combine(appDataRoot, "approval-grants.json");
    }

    public string PolicyFile => _policyFile;

    /// <summary>An empty policy: preview consent only, no second approval, no identity declared.</summary>
    public static ApprovalPolicy Default => new(
        new Dictionary<string, ApprovalRequirement>(StringComparer.OrdinalIgnoreCase), 15, null);

    // --- Policy -------------------------------------------------------------

    /// <summary>Reads the policy. An unreadable policy is reported, not defaulted.</summary>
    /// <remarks>
    /// Fails closed on every failure mode, including a file written by a newer build. A policy this build cannot
    /// interpret is not the same as no policy, and treating it as one would let a downgrade quietly remove an
    /// approval requirement.
    /// </remarks>
    public (ApprovalPolicy? Policy, bool ReadFailed) ReadPolicy()
    {
        var read = JsonStore.Read<ApprovalPolicy>(_policyFile, PolicyKind);
        switch (read.Status)
        {
            case StoreStatus.Ok: return (read.Value!, false);
            case StoreStatus.Missing: return (Default, false);
            default:
                _logger.Error("Approval policy could not be read", new InvalidDataException(read.Describe(_policyFile)));
                return (null, true);
        }
    }

    public OperationResult SetPolicy(ApprovalPolicy policy, OperationContext ctx)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(ctx);

        try
        {
            // Atomic: an interrupted write leaves the previous policy intact rather than a truncated one that
            // would refuse every privileged operation until someone noticed and repaired it.
            JsonStore.Write(_policyFile, policy, PolicyKind);
            JsonStore.ClearBackup(_policyFile);

            ctx.Log(DiagnosticSeverity.Success,
                $"Policy saved: {policy.Requirements.Count} operation(s) with a specific requirement, "
                + $"grants last {policy.EffectiveGrantLifetimeMinutes} minute(s).");
            return ctx.Complete(OperationResultKind.Completed, "Approval policy saved.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Error("Approval policy could not be written", ex);
            return ctx.Complete(OperationResultKind.Failed, $"The policy could not be written: {ex.Message}");
        }
    }

    /// <summary>
    /// Declares who is operating this machine.
    /// </summary>
    /// <remarks>
    /// A fingerprint is derived from the technician's public key so the audit trail records something checkable.
    /// WinTune does not hold or request the private key, and it cannot verify that the person running it is the
    /// person named - that is stated rather than implied.
    /// </remarks>
    public OperationResult DeclareIdentity(string displayName, string publicKeyPem, OperationContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        if (string.IsNullOrWhiteSpace(displayName))
        {
            return ctx.Complete(OperationResultKind.Failed, "A display name is required.");
        }

        var fingerprint = Fingerprint(publicKeyPem);
        if (fingerprint is null)
        {
            return ctx.Complete(OperationResultKind.Failed, "That is not a readable public key, so no fingerprint could be recorded.");
        }

        var (policy, failed) = ReadPolicy();
        if (failed || policy is null)
        {
            return ctx.Complete(OperationResultKind.Failed, "The policy could not be read, so the identity was not recorded.");
        }

        SetPolicy(policy with { Identity = new TechnicianIdentity(displayName.Trim(), fingerprint, DateTimeOffset.UtcNow) }, ctx);
        ctx.Log(DiagnosticSeverity.Info,
            "This is a self-declared identity. Anyone with access to this machine can record a different name; "
            + "it makes the audit trail attributable, not authenticated.");

        return ctx.Complete(OperationResultKind.Completed, $"Identity recorded as {displayName.Trim()}.");
    }

    /// <summary>Short, stable identifier for a public key. Never the key itself.</summary>
    internal static string? Fingerprint(string? publicKeyPem)
    {
        if (string.IsNullOrWhiteSpace(publicKeyPem)) return null;
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PackageTrustService.StripPem(publicKeyPem)), out _);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(key.ExportSubjectPublicKeyInfo()))[..16];
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    // --- Grants -------------------------------------------------------------

    private (List<ApprovalGrant> Grants, bool ReadFailed) ReadGrants()
    {
        var read = JsonStore.ReadList<ApprovalGrant>(_grantFile, GrantKind);
        return (read.Value ?? [], read.ReadFailed);
    }

    private void WriteGrants(List<ApprovalGrant> grants)
    {
        // Atomic, so a crash while consuming an approval cannot leave a half-written list that either re-admits a
        // spent approval or discards a live one.
        JsonStore.WriteList(_grantFile, grants, GrantKind);
        JsonStore.ClearBackup(_grantFile);
    }

    /// <summary>
    /// Issues an approval for one exact preview.
    /// </summary>
    /// <remarks>
    /// The fingerprint is computed by the caller from the preview that was actually shown, so this method cannot
    /// approve something the user did not see even if a caller passes a stale preview.
    /// </remarks>
    public ApprovalDecision Grant(string operationId, string previewFingerprint, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(previewFingerprint);

        var (policy, failed) = ReadPolicy();
        if (failed || policy is null)
        {
            // Fails closed. A policy file that cannot be read must not degrade into "no policy".
            return new ApprovalDecision(ApprovalVerdict.PolicyUnreadable, false, null,
                "The approval policy could not be read, so nothing requiring approval can be approved.",
                "Fix or remove the policy file. Until then this operation is refused rather than allowed.");
        }

        if (policy.For(operationId) == ApprovalRequirement.Prohibited)
        {
            return new ApprovalDecision(ApprovalVerdict.Prohibited, false, null,
                $"This machine's policy prohibits {operationId}.",
                "Remove it from the policy's prohibited list if that is wrong.");
        }

        if (policy.For(operationId) == ApprovalRequirement.PreviewOnly)
        {
            return new ApprovalDecision(ApprovalVerdict.NotRequired, true, null,
                $"{operationId} needs ordinary preview consent only.",
                "None.");
        }

        if (policy.Identity is null)
        {
            // Refused rather than allowed anonymously. An audit record of a privileged operation that names nobody
            // is not an audit record.
            return new ApprovalDecision(ApprovalVerdict.NoIdentityDeclared, false, null,
                $"This machine's policy requires a second approval for {operationId} and no technician identity is declared, "
                + "so the approval cannot be attributed to anyone.",
                "Declare an identity before approving an operation that needs extra consent.");
        }

        var grant = new ApprovalGrant(
            Guid.NewGuid().ToString("N")[..12],
            operationId,
            previewFingerprint,
            policy.Identity.DisplayName,
            now,
            now.AddMinutes(policy.EffectiveGrantLifetimeMinutes));

        var (grants, grantsFailed) = ReadGrants();
        if (grantsFailed)
        {
            return new ApprovalDecision(ApprovalVerdict.PolicyUnreadable, false, null,
                "Existing approvals could not be read, so issuing another could produce a duplicate. Nothing was issued.",
                "Fix or remove the grants file.");
        }

        // Expired grants are dropped on write rather than accumulating, but an unknown grant id must never resolve
        // to a fresh one, so identity is checked against the live list rather than by pattern.
        WriteGrants([.. grants.Where(g => !g.IsExpiredAt(now)), grant]);

        _logger.Info("Second approval granted", new
        {
            grant.GrantId, grant.OperationId, grant.GrantedBy, expires = grant.ExpiresUtc
        });

        return new ApprovalDecision(ApprovalVerdict.Granted, true, grant.GrantId,
            grant.Describe() + $" It applies only to this preview and expires at {grant.ExpiresUtc.ToLocalTime():HH:mm:ss}.",
            "Run the operation now; the approval is consumed on use.");
    }

    /// <summary>
    /// Decides whether an operation may proceed, consuming the approval if one was needed.
    /// </summary>
    /// <remarks>
    /// Consuming on use is what makes a grant single-use. Re-checking the preview fingerprint here is what stops
    /// an approval for one set of paths from carrying over to a different one.
    /// </remarks>
    public ApprovalDecision Authorise(string operationId, string previewFingerprint, string? grantId, DateTimeOffset now)
    {
        var (policy, failed) = ReadPolicy();
        if (failed || policy is null)
        {
            return new ApprovalDecision(ApprovalVerdict.PolicyUnreadable, false, null,
                "The approval policy could not be read, so this operation is refused.",
                "Fix or remove the policy file.");
        }

        if (policy.For(operationId) == ApprovalRequirement.Prohibited)
        {
            return new ApprovalDecision(ApprovalVerdict.Prohibited, false, null,
                $"This machine's policy prohibits {operationId}.",
                "Remove it from the policy's prohibited list if that is wrong.");
        }

        if (policy.For(operationId) == ApprovalRequirement.PreviewOnly)
        {
            return new ApprovalDecision(ApprovalVerdict.NotRequired, true, null,
                $"{operationId} needs ordinary preview consent only.",
                "None.");
        }

        if (string.IsNullOrWhiteSpace(grantId))
        {
            return new ApprovalDecision(ApprovalVerdict.GrantUnknown, false, null,
                $"{operationId} requires a second approval and none was presented.",
                "Approve the preview that was just shown, then run the operation.");
        }

        var (grants, grantsFailed) = ReadGrants();
        if (grantsFailed)
        {
            return new ApprovalDecision(ApprovalVerdict.PolicyUnreadable, false, null,
                "Approvals could not be read, so this operation is refused.",
                "Fix or remove the grants file.");
        }

        var grant = grants.FirstOrDefault(g => string.Equals(g.GrantId, grantId, StringComparison.Ordinal));
        if (grant is null) return Refuse(ApprovalVerdict.GrantUnknown, grantId, "No such approval exists on this machine.", "Approve the preview again.");
        if (!string.Equals(grant.OperationId, operationId, StringComparison.OrdinalIgnoreCase))
        {
            return Refuse(ApprovalVerdict.GrantForAnotherOperation, grantId,
                $"That approval is for {grant.OperationId}, not {operationId}.", "Approve the preview for this operation.");
        }
        if (grant.IsExpiredAt(now))
        {
            return Refuse(ApprovalVerdict.GrantExpired, grantId,
                $"That approval expired at {grant.ExpiresUtc.ToLocalTime():HH:mm:ss}.", "Approve the preview again.");
        }
        if (!string.Equals(grant.PreviewFingerprint, previewFingerprint, StringComparison.Ordinal))
        {
            // The preview changed between approval and execution, so what was approved is not what would run.
            return Refuse(ApprovalVerdict.PreviewChangedSinceApproval, grantId,
                "The set of items is different from the one that was approved.",
                "Review the new preview and approve it before running.");
        }

        WriteGrants([.. grants.Where(g => !string.Equals(g.GrantId, grantId, StringComparison.Ordinal))]);

        _logger.Info("Second approval consumed", new { grant.GrantId, grant.OperationId, grant.GrantedBy });
        return new ApprovalDecision(ApprovalVerdict.Granted, true, grant.GrantId,
            "Approval accepted and consumed. It cannot be used again.", "None.");
    }

    private ApprovalDecision Refuse(ApprovalVerdict verdict, string grantId, string explanation, string nextAction) =>
        new(verdict, false, grantId, explanation, nextAction);

    // --- Reporting ----------------------------------------------------------

    /// <summary>Reports the policy and any outstanding approvals.</summary>
    public Task<OperationResult> ReportAsync(OperationContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var (policy, failed) = ReadPolicy();
        if (failed || policy is null)
        {
            ctx.Log(DiagnosticSeverity.Error,
                "The approval policy could not be read. Operations requiring a second approval are being refused rather than allowed.");
            return Task.FromResult(ctx.Complete(OperationResultKind.Failed, "The approval policy could not be read."));
        }

        ctx.Log(DiagnosticSeverity.Info, policy.Identity is { } identity
            ? $"Operating as {identity.Summary}."
            : "No technician identity is declared. Approvals cannot be attributed to anyone.");

        if (policy.Requirements.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Info, "No operation has a specific approval requirement; ordinary preview consent applies to all.");
        }
        else
        {
            foreach (var (operationId, requirement) in policy.Requirements.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                ctx.Log(requirement == ApprovalRequirement.Prohibited ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info,
                    $"{operationId}: {requirement}");
            }
        }

        var (grants, _) = ReadGrants();
        var live = grants.Where(g => !g.IsExpiredAt(DateTimeOffset.UtcNow)).ToList();
        ctx.Log(DiagnosticSeverity.Info, live.Count == 0
            ? "No approvals are outstanding."
            : $"{live.Count} approval(s) outstanding, each valid for at most {policy.EffectiveGrantLifetimeMinutes} minute(s) and usable once.");

        ctx.Log(DiagnosticSeverity.Info,
            "Identity is self-declared. Anyone with access to this machine can record a different name, so the audit trail is attributable rather than authenticated.");

        return Task.FromResult(ctx.Complete(OperationResultKind.Information,
            policy.Requirements.Count == 0
                ? "No operation requires a second approval on this machine."
                : $"{policy.Requirements.Count} operation(s) have a specific approval requirement."));
    }

    /// <summary>
    /// Computes the fingerprint of a preview.
    /// </summary>
    /// <remarks>
    /// Two-phase consent is only meaningful if the fingerprint is derived from the content that was displayed. It
    /// is a SHA-256 over the sorted, exact item list, so reordering does not invalidate an approval but any
    /// change of contents does.
    /// </remarks>
    public static string FingerprintPreview(IEnumerable<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var joined = string.Join("\n", items.Select(i => i ?? string.Empty).OrderBy(i => i, StringComparer.Ordinal));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(joined)))[..16];
    }
}