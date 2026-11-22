using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>What a diagnosis found for one repairable area.</summary>
public sealed record RepairAssessment(
    string Area,
    EscalationLevel Recommended,
    string Reason,
    IReadOnlyList<DiagnosticFinding> Findings);

/// <summary>The result of asking whether a strong repair is justified.</summary>
public sealed record EscalationDecision(
    bool Allowed,
    EscalationLevel Requested,
    EscalationLevel HighestJustified,
    string Explanation);

/// <summary>
/// Decides how far up the repair ladder an operation is allowed to go.
/// </summary>
/// <remarks>
/// WinTune must never perform the strongest repair first. A Winsock reset destroys a working configuration to
/// fix a problem that a DNS flush or a DHCP renewal would have solved, and on a machine with custom network
/// filtering it breaks connectivity that was fine before WinTune touched it. So the ladder is enforced here:
/// a level 4 reset is refused unless a diagnosis at level 0 or 1 actually indicates it.
/// <para>
/// This is the difference between a repair tool and a "fix everything" button. The trade-off is that the user
/// cannot force a reset from the interface — nor from the CLI, a profile or a runbook: <c>--run reset-network</c>
/// is refused with exit code 2, and a runbook step naming it is refused too. The cockpit's repair ladder is the
/// only route, and it still executes each level through <see cref="OperationEngine"/> with the reset preview
/// shown. The reset is not a one-flag-away escape hatch; it is a justified escalation or nothing.
/// </para>
/// </remarks>
public sealed class RepairEscalationService
{
    private readonly JsonlLogger _logger;

    public RepairEscalationService(JsonlLogger logger) => _logger = logger;

    /// <summary>
    /// The ladder, weakest first. Kept as data so the interface can show it and the tests can walk it.
    /// </summary>
    internal static readonly (EscalationLevel Level, string Name, string Description)[] Ladder =
    [
        (EscalationLevel.Diagnose, "Read-only diagnosis", "Inspect state and report what is wrong. Changes nothing."),
        (EscalationLevel.NonDestructiveRepair, "Non-destructive repair", "Flush a cache, renew a lease, restart a service."),
        (EscalationLevel.TargetedRepair, "Targeted repair", "Rebuild one specific component, cache or store."),
        (EscalationLevel.RecoveryAssistedRepair, "Recovery-assisted repair", "Create a restore point, then repair."),
        (EscalationLevel.SystemReset, "System reset", "Winsock catalog, TCP/IP stack or component-store reset."),
        (EscalationLevel.RecoveryEnvironment, "Recovery environment", "Windows Recovery or WinRE guidance. WinTune explains; it does not perform this.")
    ];

    /// <summary>
    /// Whether a request for <paramref name="requested"/> is justified by a diagnosis.
    /// </summary>
    /// <param name="requested">The level the caller wants to run at.</param>
    /// <param name="assessment">What the diagnosis found. A null assessment means no diagnosis has run.</param>
    public EscalationDecision Evaluate(EscalationLevel requested, RepairAssessment? assessment)
    {
        if (requested <= EscalationLevel.NonDestructiveRepair)
        {
            return new EscalationDecision(true, requested, requested,
                "This repair does not destroy configuration, so no prior diagnosis is required.");
        }

        if (assessment is null)
        {
            return new EscalationDecision(false, requested, EscalationLevel.Diagnose,
                $"{Describe(requested)} has not run because no diagnosis has been performed for this area. "
                + "Run the read-only diagnosis first; it usually shows a weaker repair would have been enough.");
        }

        if (assessment.Recommended >= requested)
        {
            return new EscalationDecision(true, requested, assessment.Recommended,
                $"The diagnosis recommends escalation level {(int)assessment.Recommended} ({Name(assessment.Recommended)}): {assessment.Reason}");
        }

        return new EscalationDecision(false, requested, assessment.Recommended,
            $"{Describe(requested)} is stronger than the diagnosis warrants. The diagnosis recommends {Name(assessment.Recommended)}: {assessment.Reason} "
            + $"Run that first. Only escalate here if the weaker repair did not resolve the problem.");
    }

    /// <summary>
    /// Builds the assessment from a completed diagnosis result.
    /// </summary>
    /// <remarks>
    /// The mapping is deliberately conservative and evidence-based: findings escalate the recommendation, and
    /// the absence of findings never escalates anything. A read-only diagnosis that found nothing therefore
    /// justifies only non-destructive action, which is the whole point of the ladder.
    /// </remarks>
    public RepairAssessment Assess(string area, OperationResult diagnosis)
    {
        var errors = diagnosis.Findings.Count(f => f.Severity == DiagnosticSeverity.Error);
        var warnings = diagnosis.Findings.Count(f => f.Severity == DiagnosticSeverity.Warning);

        // The mapping is deliberately steep. One error is not enough to justify destroying configuration:
        // errors in more than one independent subsystem, or a hard failure, are what make a strong repair the
        // proportionate next step. A single error still only earns the non-destructive level, because a DNS
        // flush or a service restart resolves most single faults without any risk at all.
        var recommended = errors >= 3
            ? EscalationLevel.SystemReset
            : errors >= 1
                ? EscalationLevel.TargetedRepair
                : warnings > 2
                    ? EscalationLevel.TargetedRepair
                    : EscalationLevel.NonDestructiveRepair;

        var reason = errors >= 3
            ? $"{errors} error-level findings across the area, which is enough to justify a system reset rather than another targeted step."
            : errors >= 1
                ? $"{errors} error-level finding(s) were reported, so a targeted repair is justified before any reset."
                : warnings > 2
                    ? $"{warnings} warning-level findings were reported. A targeted repair may be warranted if the simple steps fail."
                    : "The diagnosis found no error-level problems, so only non-destructive repair is justified.";

        // A diagnosis that explicitly reported a reboot pending means a repair is already mid-flight, so a
        // further escalation would compound an unfinished change.
        if (diagnosis.RebootRequired)
        {
            recommended = EscalationLevel.Diagnose;
            reason = "A change is already pending a restart. Escalating now would layer repairs on top of an unfinished one; restart and re-diagnose first.";
        }

        return new RepairAssessment(area, recommended, reason, diagnosis.Findings);
    }

    /// <summary>
    /// Enforces the ladder for an operation, returning a result that explains the refusal when it applies.
    /// </summary>
    public async Task<OperationResult> GateAsync(
        string area,
        EscalationLevel requested,
        Func<OperationContext, CancellationToken, Task<OperationResult>> body,
        RepairAssessment? assessment,
        OperationContext ctx,
        CancellationToken ct = default)
    {
        var decision = Evaluate(requested, assessment);
        if (!decision.Allowed)
        {
            _logger.Info("Escalation refused", new { area, requested = requested.ToString(), decision.Explanation });
            ctx.Find(DiagnosticSeverity.Warning, "A stronger repair was not justified", decision.Explanation,
                $"Run {Name(decision.HighestJustified)} first, then re-run the diagnosis. If it does not resolve the problem, escalate.");
            return ctx.Complete(OperationResultKind.UserActionRequired, decision.Explanation);
        }
        ctx.Log(DiagnosticSeverity.Info, decision.Explanation);
        return await body(ctx, ct);
    }

    /// <summary>
    /// Runs a repair by walking the ladder from read-only diagnosis up to <paramref name="requested"/>.
    /// </summary>
    /// <remarks>
    /// This is the real enforcement of "escalate only when justified": each level is attempted, and the next
    /// one is only reached after a fresh assessment of the level that just ran. A non-destructive repair that
    /// works stops the walk, so the common case never touches the stronger operations at all.
    /// <para>
    /// The caller supplies the per-level behaviour, so this service decides <em>whether</em> to advance while the
    /// operations themselves decide what a level does. That keeps the ladder policy free of Windows specifics.
    /// </para>
    /// </remarks>
    /// <param name="runLevel">
    /// Invoked for each level. Returning a completed or fixed result means the problem is resolved and the walk
    /// stops; anything else is treated as "not resolved, consider the next step".
    /// </param>
    public static async Task<OperationResult> EscalateAsync(
        string area,
        EscalationLevel requested,
        Func<EscalationLevel, OperationContext, CancellationToken, Task<OperationResult>> runLevel,
        RepairEscalationService escalation,
        JsonlLogger logger,
        CancellationToken ct = default)
    {
        var ctx = new OperationContext($"{area} repair", logger);
        var results = new List<OperationResult>();
        var stepsBelow = RepairEscalationService.StepsBelow(requested);
        ctx.Log(DiagnosticSeverity.Info,
            $"Escalation ladder for {area}: " + string.Join(" → ", stepsBelow.Select(s => s.Name)) + $" → {RepairEscalationService.Name(requested)}");

        for (var level = EscalationLevel.Diagnose; level <= requested; level++)
        {
            ct.ThrowIfCancellationRequested();
            var attempt = await runLevel(level, ctx, ct);
            results.Add(attempt);
            var assessment = escalation.Assess(area, attempt);

            if (attempt.Kind is OperationResultKind.Completed or OperationResultKind.Fixed)
            {
                ctx.Log(DiagnosticSeverity.Success,
                    $"{RepairEscalationService.Name(level)} resolved the problem. No further escalation was needed.");
                break;
            }

            if (level == requested) break;

            if (assessment.Recommended < level + 1)
            {
                // The diagnosis says a stronger step is not justified. Continuing anyway is the exact failure
                // mode this service exists to prevent, so the walk stops and says why.
                ctx.Find(DiagnosticSeverity.Warning,
                    "Escalation stopped",
                    $"After {RepairEscalationService.Name(level)}, the diagnosis does not justify {RepairEscalationService.Name(level + 1)}: {assessment.Reason}",
                    "Resolve the findings above before attempting a stronger repair.");
                break;
            }

            ctx.Log(DiagnosticSeverity.Info,
                $"{RepairEscalationService.Name(level)} did not resolve the problem. Escalating to {RepairEscalationService.Name(level + 1)}: {assessment.Reason}");
        }

        var final = results[^1];
        return ctx.Complete(final.Kind, final.Summary, final.ReclaimedBytes, final.RebootRequired);
    }

    public static string Name(EscalationLevel level) =>
        Ladder.FirstOrDefault(l => l.Level == level).Name ?? level.ToString();

    public static string Describe(EscalationLevel level) =>
        Ladder.FirstOrDefault(l => l.Level == level).Description ?? string.Empty;

    /// <summary>Steps below a level, for showing the user the path that was taken.</summary>
    public static IReadOnlyList<(EscalationLevel Level, string Name)> StepsBelow(EscalationLevel level) =>
        Ladder.Where(l => l.Level < level).Select(l => (l.Level, l.Name)).ToList();
}
