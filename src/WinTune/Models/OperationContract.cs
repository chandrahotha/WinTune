namespace WinTune.Models;

/// <summary>How much damage an operation can do if it goes wrong.</summary>
/// <remarks>
/// Ordered by consequence, not by convenience. Anything <see cref="Destructive"/> requires an explicit preview
/// before it runs, and nothing may raise its own classification to make a confirmation prompt disappear.
/// </remarks>
public enum OperationRisk
{
    /// <summary>Reads state and changes nothing.</summary>
    ReadOnly = 0,

    /// <summary>Writes only inside locations Windows or the owning application can rebuild.</summary>
    Safe = 1,

    /// <summary>
    /// Removes or rewrites data that is not trivially recoverable, but is bounded and previewable.
    /// </summary>
    /// <remarks>
    /// This replaces the earlier "Review" label. "Review" described a mood rather than a consequence: it was
    /// applied to Windows Update download cache and to browser caches, which are two very different risks from
    /// each other. Naming the consequence directly is what makes a confirmation prompt mean something.
    /// </remarks>
    Destructive = 2,

    /// <summary>Changes system configuration in a way that needs elevation and cannot always be undone.</summary>
    Critical = 3
}

/// <summary>What the operation needs from the user before it can run.</summary>
public enum PrivilegeLevel
{
    /// <summary>Runs as the current user with no prompt.</summary>
    Standard = 0,

    /// <summary>Needs elevation; will prompt through UAC when run.</summary>
    Administrator = 1,

    /// <summary>Needs elevation and a restore point or equivalent recovery state first.</summary>
    AdministratorWithRecovery = 2
}

/// <summary>How strongly the operation is coupled to Windows needing a restart.</summary>
public enum RebootRequirement
{
    /// <summary>Never needs a restart.</summary>
    None = 0,

    /// <summary>A restart may be needed depending on what changed.</summary>
    Possible = 1,

    /// <summary>A restart is required for the change to take effect.</summary>
    Required = 2
}

/// <summary>Whether and how the operation can be undone.</summary>
public enum RollbackSupport
{
    /// <summary>Nothing is changed, so there is nothing to undo.</summary>
    NotApplicable = 0,

    /// <summary>Changes are recorded and the previous state can be restored by a defined path.</summary>
    Supported = 1,

    /// <summary>Only partial recovery is possible; the operation says so before it runs.</summary>
    Limited = 2,

    /// <summary>There is no way back. The user is told this before the operation runs, not after.</summary>
    None = 3
}

/// <summary>Escalation level, so a repair never performs the strongest action first.</summary>
/// <remarks>
/// The ordering is the point. A level 0 diagnosis must run before a level 4 reset, and the catalog uses this to
/// refuse a strong repair that has not been justified by a failed weaker one.
/// </remarks>
public enum EscalationLevel
{
    /// <summary>Read-only diagnosis.</summary>
    Diagnose = 0,

    /// <summary>Non-destructive repair: flush a cache, renew a lease, restart a service.</summary>
    NonDestructiveRepair = 1,

    /// <summary>Targeted repair of a specific component, cache or store.</summary>
    TargetedRepair = 2,

    /// <summary>Repair with a restore point created first.</summary>
    RecoveryAssistedRepair = 3,

    /// <summary>Broad reset: Winsock catalog, TCP/IP stack, component store.</summary>
    SystemReset = 4,

    /// <summary>Windows Recovery or WinRE guidance. WinTune does not perform this; it explains it.</summary>
    RecoveryEnvironment = 5
}

/// <summary>A condition that must hold before an operation may start.</summary>
public sealed record OperationPrecondition(
    string Description,
    Func<PreconditionResult> Check);

/// <summary>The outcome of one precondition check.</summary>
public readonly record struct PreconditionResult(bool Satisfied, string? Reason = null)
{
    public static PreconditionResult Ok() => new(true);
    public static PreconditionResult Fail(string reason) => new(false, reason);
}

/// <summary>One thing an operation is about to do, shown before anything happens.</summary>
public sealed record PreviewItem(string Category, string Path, long? Bytes, int ItemCount);

/// <summary>
/// What an operation would change, with no changes made.
/// </summary>
/// <remarks>
/// A preview is a real enumeration of the real targets through the real safety checks, not an estimate from a
/// cached list. It is the single most important honesty mechanism in the product: it is the difference between
/// "cleaning junk files" and "removing these 1,284 files, 4.2 GB, from these five locations".
/// </remarks>
public sealed record OperationPreview(
    IReadOnlyList<PreviewItem> Items,
    IReadOnlyList<DiagnosticFinding> Notes)
{
    public long TotalBytes => Items.Sum(i => i.Bytes ?? 0);
    public int TotalItems => Items.Sum(i => i.ItemCount);
    public bool IsEmpty => Items.Count == 0 || TotalItems == 0;

    public string Summary => IsEmpty
        ? "Nothing would be changed by this operation."
        : $"Would affect {TotalItems:N0} item(s) totalling {WinTune.Services.CleanupService.FormatBytes(TotalBytes)} across {Items.Count} location(s).";
}
