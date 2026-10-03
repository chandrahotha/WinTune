using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// The universal operation contract.
/// </summary>
/// <remarks>
/// Every invocable operation declares what it is, what it needs, what it would change, how it proves it
/// worked, and whether it can be undone. The cockpit, the CLI, the scheduler and the runbook engine all read
/// this one description, so an operation cannot be safe in the interface and reckless from a script, and a
/// new operation cannot be added to automation without also declaring its risk.
/// <para>
/// The contract is metadata plus three behaviours. The behaviours are what make it real: a preview that
/// enumerates the real targets through the real safety checks, a precondition list that can refuse to run, and
/// a verification step that re-reads state instead of assuming success.
/// </para>
/// </remarks>
public sealed record OperationContract
{
    public required string Id { get; init; }

    /// <summary>Stable major version. Bumped when an operation's behaviour changes in a breaking way.</summary>
    public int Version { get; init; } = 1;

    public required string DisplayName { get; init; }
    public required string Category { get; init; }
    public required string Description { get; init; }

    public required OperationRisk Risk { get; init; }
    public required PrivilegeLevel Privilege { get; init; }
    public EscalationLevel Escalation { get; init; } = EscalationLevel.Diagnose;
    public RebootRequirement Reboot { get; init; } = RebootRequirement.None;
    public RollbackSupport Rollback { get; init; } = RollbackSupport.NotApplicable;

    /// <summary>Cheapest tier that may run this operation. Community is <see cref="ProTier.Community"/>.</summary>
    public required ProTier MinimumTier { get; init; }

    /// <summary>
    /// Enumerates what the operation would change, without changing it. Required for anything above
    /// <see cref="OperationRisk.Safe"/>; the engine refuses a preview-less destructive operation.
    /// </summary>
    public Func<OperationContext, CancellationToken, Task<OperationPreview>>? Preview { get; init; }

    /// <summary>Conditions checked before execution. A failed precondition stops the operation.</summary>
    public IReadOnlyList<OperationPrecondition> Preconditions { get; init; } = [];

    /// <summary>
    /// Re-reads real system state to confirm the change took effect. Required for anything that claims
    /// <see cref="OperationResultKind.Fixed"/>.
    /// </summary>
    public Func<OperationContext, CancellationToken, Task<VerificationOutcome>>? Verify { get; init; }

    /// <summary>The actual change.</summary>
    public required Func<OperationContext, CancellationToken, Task<OperationResult>> Execute { get; init; }

    public bool RequiresElevation => Privilege != PrivilegeLevel.Standard;
    public bool IsReadOnly => Risk == OperationRisk.ReadOnly;
    public bool SupportsPreview => Preview is not null;
    public bool SupportsVerification => Verify is not null;

    /// <summary>Risk label shown in a confirmation prompt, naming the consequence rather than a mood.</summary>
    public string RiskLabel => Risk switch
    {
        OperationRisk.ReadOnly => "Read-only",
        OperationRisk.Safe => "Low risk",
        OperationRisk.Destructive => "Destructive",
        _ => "Critical"
    };

    /// <summary>Plain-language statement of whether this can be undone. Shown before, not after.</summary>
    /// <remarks>
    /// Keyed on risk as well as rollback support. <see cref="RollbackSupport.NotApplicable"/> used to render as
    /// "This operation only reads state, so there is nothing to undo" for every operation that declared it, which is
    /// false for anything that writes without needing to be undone - a report, an export, a baseline capture. A user
    /// reading that line was told the operation changes nothing when it creates a file. The sentence now matches
    /// what the operation actually does.
    /// </remarks>
    public string ReversibilityStatement => (Risk, Rollback) switch
    {
        (_, RollbackSupport.Supported) => "Changes made by this operation can be reversed from the recorded recovery state.",
        (_, RollbackSupport.Limited) => "Only partial recovery is possible. Windows may rebuild some of the affected state, but not all of it.",
        (_, RollbackSupport.None) => "This cannot be undone once it completes. Any affected data will be permanently removed.",
        (OperationRisk.ReadOnly, _) => "This operation only reads state, so there is nothing to undo.",
        _ => "This operation writes only inside locations the application or Windows can rebuild, so there is nothing to undo."
    };

    /// <summary>Statement of restart impact.</summary>
    public string RebootStatement => Reboot switch
    {
        RebootRequirement.None => "This operation does not require a restart.",
        RebootRequirement.Possible => "A restart may be needed depending on what changed. WinTune will say so in the report if that happens.",
        _ => "Windows must be restarted before this change takes full effect."
    };

    /// <summary>
    /// A consistent description of what the user is about to agree to. Every confirmation prompt in the
    /// product is built from this, so it cannot drift between the cockpit and the CLI.
    /// </summary>
    public string BuildConsentText(OperationPreview? preview = null)
    {
        var lines = new List<string>
        {
            $"Operation : {DisplayName} (v{Version})",
            $"Risk      : {RiskLabel}",
            $"Privilege : {Privilege switch { PrivilegeLevel.Standard => "No administrator rights needed", PrivilegeLevel.Administrator => "Administrator rights will be requested", _ => "Administrator rights and a recovery point are required" }}",
            $"Reversible: {ReversibilityStatement}",
            $"Restart   : {RebootStatement}"
        };

        // A strong operation must show the weaker ones that come first, so the user can see it is not the
        // first thing to try.
        if (Escalation > EscalationLevel.NonDestructiveRepair)
        {
            var ladder = string.Join(" → ", RepairEscalationService.StepsBelow(Escalation).Select(s => s.Name));
            lines.Add($"Escalation: level {(int)Escalation} ({Name(Escalation)})");
            if (ladder.Length > 0) lines.Add($"            weaker steps first: {ladder}");
        }

        if (preview is not null)
        {
            lines.Add("");
            lines.Add(preview.IsEmpty
                ? "Nothing would be changed."
                : $"This would affect {preview.TotalItems:N0} item(s) totalling {CleanupService.FormatBytes(preview.TotalBytes)}:");
            foreach (var item in preview.Items)
                lines.Add($"  • {item.Category}: {item.ItemCount:N0} item(s), {CleanupService.FormatBytes(item.Bytes ?? 0)} — {item.Path}");
            foreach (var note in preview.Notes)
                lines.Add($"  ! {note.Title}: {note.Detail}");
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Level name, shared with the escalation service so the two never disagree.</summary>
    private static string Name(EscalationLevel level) => RepairEscalationService.Name(level);

    /// <summary>Machine-readable form for <c>--list-ops</c> and runbook authoring.</summary>
    public OperationDescriptor ToDescriptor() => new(
        Id,
        DisplayName,
        Category,
        MinimumTier.ToString(),
        RequiresElevation,
        IsReadOnly,
        Risk.ToString(),
        Escalation.ToString(),
        Reboot.ToString(),
        Rollback.ToString(),
        SupportsPreview,
        SupportsVerification,
        Description);
}

/// <summary>Whether verification confirmed the change, and what it observed.</summary>
public sealed record VerificationOutcome(
    bool Confirmed,
    string Observed,
    string? RecommendedAction = null)
{
    public static VerificationOutcome Success(string observed) => new(true, observed);
    public static VerificationOutcome NotConfirmed(string observed, string? action = null) => new(false, observed, action);
}
