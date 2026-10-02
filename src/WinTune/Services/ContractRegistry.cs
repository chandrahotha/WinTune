using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// Holds the preview and verification implementations for the operations in one <see cref="OperationCatalog"/>.
/// </summary>
/// <remarks>
/// This is deliberately an instance rather than static state. Static registries couple every catalog, engine and
/// test in the process to one shared map, which makes parallel test runs order-dependent and lets one container
/// observe another's registrations. Scoping the registry to a catalog means a contract's preview and verification
/// can only ever come from the same composition root that defined the operation.
/// <para>
/// Registration happens once at composition time; lookups happen at runtime and may be concurrent, so the maps
/// are copy-on-write behind a lock. Reads are then a single volatile read with no contention, which keeps the hot
/// path — resolving a contract before every operation — free of locking.
/// </para>
/// </remarks>
public sealed class ContractRegistry
{
    private readonly object _gate = new();
    private volatile Dictionary<string, Func<OperationContext, CancellationToken, Task<OperationPreview>>> _previews =
        new(StringComparer.OrdinalIgnoreCase);
    private volatile Dictionary<string, Func<OperationContext, CancellationToken, Task<VerificationOutcome>>> _verifications =
        new(StringComparer.OrdinalIgnoreCase);
    private volatile Dictionary<string, List<OperationPrecondition>> _preconditions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Registers the preview that enumerates what an operation would change.</summary>
    public void RegisterPreview(string id, Func<OperationContext, CancellationToken, Task<OperationPreview>> preview)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("An operation id is required.", nameof(id));
        ArgumentNullException.ThrowIfNull(preview);
        var key = OperationCatalog.Normalize(id);
        lock (_gate)
        {
            var next = new Dictionary<string, Func<OperationContext, CancellationToken, Task<OperationPreview>>>(_previews, StringComparer.OrdinalIgnoreCase)
            {
                [key] = preview
            };
            _previews = next;
        }
    }

    /// <summary>Registers the verification that re-reads system state after an operation runs.</summary>
    public void RegisterVerification(string id, Func<OperationContext, CancellationToken, Task<VerificationOutcome>> verify)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("An operation id is required.", nameof(id));
        ArgumentNullException.ThrowIfNull(verify);
        var key = OperationCatalog.Normalize(id);
        lock (_gate)
        {
            var next = new Dictionary<string, Func<OperationContext, CancellationToken, Task<VerificationOutcome>>>(_verifications, StringComparer.OrdinalIgnoreCase)
            {
                [key] = verify
            };
            _verifications = next;
        }
    }

    /// <summary>The preview for an operation, or null when none is registered.</summary>
    public Func<OperationContext, CancellationToken, Task<OperationPreview>>? FindPreview(string? id) =>
        id is not null && _previews.TryGetValue(OperationCatalog.Normalize(id), out var preview) ? preview : null;

    /// <summary>The verification for an operation, or null when none is registered.</summary>
    public Func<OperationContext, CancellationToken, Task<VerificationOutcome>>? FindVerification(string? id) =>
        id is not null && _verifications.TryGetValue(OperationCatalog.Normalize(id), out var verify) ? verify : null;

    /// <summary>Adds a precondition an operation must satisfy before it may start.</summary>
    public void RegisterPrecondition(string id, OperationPrecondition precondition)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("An operation id is required.", nameof(id));
        ArgumentNullException.ThrowIfNull(precondition);
        var key = OperationCatalog.Normalize(id);
        lock (_gate)
        {
            var next = new Dictionary<string, List<OperationPrecondition>>(_preconditions, StringComparer.OrdinalIgnoreCase);
            if (!next.TryGetValue(key, out var list)) next[key] = list = [];
            // Guard against registering the same condition twice: a duplicated check costs a duplicate probe
            // and, worse, reports the same failure twice in the user's findings.
            if (list.Any(p => string.Equals(p.Description, precondition.Description, StringComparison.Ordinal))) return;
            list.Add(precondition);
            next[key] = [.. list];
            _preconditions = next;
        }
    }

    /// <summary>The preconditions registered for an operation, in registration order.</summary>
    public IReadOnlyList<OperationPrecondition> FindPreconditions(string? id) =>
        id is not null && _preconditions.TryGetValue(OperationCatalog.Normalize(id), out var list) ? list : [];

    /// <summary>Ids that have a registered preview. Used by tests to assert coverage.</summary>
    public IReadOnlyCollection<string> RegisteredPreviewIds => _previews.Keys;

    /// <summary>Ids that have a registered verification. Used by tests to assert coverage.</summary>
    public IReadOnlyCollection<string> RegisteredVerificationIds => _verifications.Keys;

    /// <summary>Ids that have at least one registered precondition. Used by tests to assert coverage.</summary>
    public IReadOnlyCollection<string> RegisteredPreconditionIds => _preconditions.Keys;
}
