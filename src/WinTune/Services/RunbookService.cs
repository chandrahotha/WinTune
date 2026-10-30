using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>A single validated step in a runbook or batch queue.</summary>
public sealed record RunbookStep(
      string OperationId,
      bool StopOnFailure = true,
      string? Label = null,
      IReadOnlyList<StepCondition>? Conditions = null,
      bool DeferIfRebootPending = false)
{
    public string DisplayLabel => string.IsNullOrWhiteSpace(Label) ? OperationId : Label!;

    /// <summary>Conditions attached to this step; empty when it always runs.</summary>
    public IReadOnlyList<StepCondition> ConditionsToCheck => Conditions ?? [];

    /// <summary>True when the step declares at least one condition or a restart deferral.</summary>
    public bool IsConditional => ConditionsToCheck.Count > 0 || DeferIfRebootPending;
  }

/// <summary>A named, ordered sequence of operations.</summary>
public sealed record RunbookDefinition(
    string Name,
    string Description,
    IReadOnlyList<RunbookStep> Steps)
{
    public bool IsEmpty => Steps.Count == 0;
}

/// <summary>The outcome of one step inside a run, kept for the report and the CLI envelope.</summary>
public sealed record RunbookStepOutcome(
    string OperationId,
    OperationResultKind Kind,
    string Summary,
    bool Failed,
    bool Skipped);

/// <summary>Everything one run produced: per-step outcomes plus the results worth reporting.</summary>
public sealed record RunbookRunResult(
    string RunbookName,
    string ProfileName,
    OperationResultKind Kind,
    string Summary,
    IReadOnlyList<RunbookStepOutcome> Steps,
    IReadOnlyList<OperationResult> Results,
    DateTimeOffset Started,
    DateTimeOffset Completed,
    bool Cancelled)
{
    public TimeSpan Duration => Completed - Started;
    public long TotalReclaimedBytes
    {
        get
        {
            long total = 0;
            foreach (var result in Results) total += result.ReclaimedBytes ?? 0;
            return total;
        }
    }

    public int FailedSteps => Steps.Count(s => s.Failed);
    public int SkippedSteps => Steps.Count(s => s.Skipped);
}

/// <summary>
/// Executes JSON-defined operation sequences: runbook profiles, ad-hoc batches and scheduled runs.
/// </summary>
/// <remarks>
/// Steps are resolved only through <see cref="OperationCatalog"/>, and the tier gate is re-checked per step
/// rather than once at the start, so a profile that mixes free and Pro work runs the free work and refuses the
/// paid work instead of failing wholesale. Steps run strictly in order: Windows repair operations mutate shared
/// state (services, the component store, the TCP/IP stack) and running them concurrently would race.
/// </remarks>
public sealed class RunbookService
{
    internal const int MaxSteps = 64;
    private const long MaxProfileBytes = 256 * 1024;

    private readonly OperationCatalog _catalog;
    private readonly ProLicensingService _license;
    private readonly OperationEngine _engine;
    private readonly JsonlLogger _logger;

    /// <summary>
    /// Evaluates the conditions attached to a step. Null when the service was constructed without one, in
    /// which case a conditional step is refused rather than assumed to be satisfied.
    /// </summary>
    private readonly ConditionEvaluator? _conditions;

    /// <summary>Records deferred work. Null disables the restart deferral rather than guessing at it.</summary>
    private readonly RebootCoordinator? _reboots;

    public RunbookService(OperationCatalog catalog, ProLicensingService license, OperationEngine engine, JsonlLogger logger,
        ConditionEvaluator? conditions = null, RebootCoordinator? reboots = null)
    {
        _conditions = conditions;
        _reboots = reboots;
        _catalog = catalog;
        _license = license;
        _engine = engine;
        _logger = logger;
    }

    /// <summary>
    /// Parses a runbook from JSON. Unknown operations, duplicates, empty sequences and oversized files are all
    /// rejected here, so a profile can never reach the execution loop half-understood.
    /// </summary>
    public OperationResult Parse(string json, out RunbookDefinition? definition)
    {
        definition = null;
        var name = "Runbook parse";

        if (string.IsNullOrWhiteSpace(json))
            return Failure(name, "The runbook JSON is empty.");
        if (json.Length > MaxProfileBytes)
            return Failure(name, $"The runbook is {json.Length} characters, which exceeds the {MaxProfileBytes}-character limit.");

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var profileName = ReadString(root, "name") ?? ReadString(root, "profile") ?? "runbook";
            var description = ReadString(root, "description") ?? "";

            if (!root.TryGetProperty("steps", out var stepsElement) || stepsElement.ValueKind != JsonValueKind.Array)
                return Failure(name, "The runbook has no 'steps' array.");

            var steps = new List<RunbookStep>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var element in stepsElement.EnumerateArray())
            {
                if (steps.Count >= MaxSteps)
                    return Failure(name, $"The runbook has more than {MaxSteps} steps.");

                // A step is either a bare operation name or an object naming one. Anything else is rejected
                // rather than partially interpreted.
                if (element.ValueKind is not (JsonValueKind.String or JsonValueKind.Object))
                    return Failure(name, $"A step must be an operation name or an object, not {element.ValueKind}.");

                var operationId = element.ValueKind == JsonValueKind.String
                    ? element.GetString()
                    : ReadString(element, "operation") ?? ReadString(element, "id");

                if (string.IsNullOrWhiteSpace(operationId))
                    return Failure(name, "A step does not name an operation.");
                if (!_catalog.TryGet(operationId, out var operation))
                    return Failure(name, $"Step '{operationId}' is not a WinTune operation. Run --list-ops to see the available names.");
                if (!seen.Add(operation.Id))
                    return Failure(name, $"Step '{operation.Id}' appears more than once in this runbook.");

                // Default to stopping on failure. Only an explicit false opts out of that.
                var stopOnFailure = true;
                if (element.ValueKind == JsonValueKind.Object
                    && element.TryGetProperty("stopOnFailure", out var stopProp)
                    && stopProp.ValueKind is JsonValueKind.False or JsonValueKind.True)
                {
                    stopOnFailure = stopProp.ValueKind != JsonValueKind.False;
                }
                steps.Add(new RunbookStep(operation.Id, stopOnFailure, ReadString(element, "label")));
            }

            if (steps.Count == 0)
                return Failure(name, "The runbook has no steps.");

            definition = new RunbookDefinition(profileName, description, steps);
            return new OperationResult(
                $"RUN-{DateTime.Now:yyyyMMdd-HHmmss}",
                name,
                OperationResultKind.Information,
                $"Runbook '{profileName}' validated: {steps.Count} step(s), every operation recognized.",
                [new DiagnosticFinding("F-001", DiagnosticSeverity.Success, "Runbook valid", string.Join(", ", steps.Select(s => s.OperationId)))],
                [],
                DateTimeOffset.Now,
                DateTimeOffset.Now);
        }
        catch (JsonException ex)
        {
            return Failure(name, $"The runbook is not valid JSON: {ex.Message}");
        }
    }

    /// <summary>Reads a runbook from disk, applying the size limit before the file is loaded.</summary>
    public OperationResult LoadFromFile(string path, out RunbookDefinition? definition)
    {
        definition = null;
        var name = "Runbook load";
        try
        {
            if (!File.Exists(path))
                return Failure(name, $"No runbook file was found at '{path}'.");
            var info = new FileInfo(path);
            if (info.Length > MaxProfileBytes)
                return Failure(name, $"The runbook file is {info.Length} bytes, which exceeds the {MaxProfileBytes}-byte limit.");
            return Parse(File.ReadAllText(path), out definition);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure(name, $"The runbook file could not be read: {ex.Message}");
        }
    }

    /// <summary>
    /// Runs a validated runbook to completion.
    /// </summary>
    /// <param name="context">
    /// Parent context. Each step also gets its own <see cref="OperationContext"/> so per-step reports, history
    /// and the audit log stay attributable to one operation rather than to the whole batch.
    /// </param>
    public async Task<RunbookRunResult> RunAsync(
        RunbookDefinition runbook,
        string profileName,
        JsonlLogger logger,
        CancellationToken ct = default,
        IProgress<RunbookStepOutcome>? progress = null)
    {
        var started = DateTimeOffset.UtcNow;
        var outcomes = new List<RunbookStepOutcome>();
        var results = new List<OperationResult>();
        var stopped = false;
        var stepsTaken = 0;
        _logger.Info("Runbook run started", new { runbook = runbook.Name, profile = profileName, steps = runbook.Steps.Count });

        foreach (var (step, index) in runbook.Steps.Select((s, i) => (s, i)))
        {
            stepsTaken = index;
            if (ct.IsCancellationRequested)
            {
                stopped = true;
                // Every remaining step is recorded as skipped, not just the one cancellation was noticed at,
                // so the report shows the whole picture of what did and did not run.
                foreach (var remaining in runbook.Steps.Skip(stepsTaken))
                {
                    outcomes.Add(new RunbookStepOutcome(remaining.OperationId, OperationResultKind.Failed, "Skipped because the run was cancelled.", Failed: false, Skipped: true));
                    progress?.Report(outcomes[^1]);
                }
                break;
            }

            if (!_catalog.TryGet(step.OperationId, out var operation))
            {
                // Parse already rejects unknown names; this guards the programmatic path too.
                outcomes.Add(new RunbookStepOutcome(step.OperationId, OperationResultKind.Failed, "Operation is not in the catalog.", Failed: true, Skipped: false));
                progress?.Report(outcomes[^1]);
                if (step.StopOnFailure) break;
                continue;
            }

            if (operation.MinimumTier != ProTier.Community && !_license.IsUnlocked(operation.MinimumTier, out var gateMessage))
            {
                // Paid work is refused; free work in the same profile still runs.
                var gate = Gated(logger, operation, gateMessage);
                results.Add(gate);
                outcomes.Add(new RunbookStepOutcome(operation.Id, gate.Kind, gateMessage, Failed: false, Skipped: true));
                progress?.Report(outcomes[^1]);
                continue;
            }

            if (!_catalog.IsDirectlyInvokable(operation))
            {
                // The ladder, not a runbook, is the only route to an escalation-only operation. A runbook steps
                // straight at the operation with no diagnosis in front of it, so allowing one here would be the
                // "strongest repair first" shortcut this rule exists to prevent - including for scheduled runs.
                var refusal = new OperationResult(
                    $"OP-{DateTimeOffset.Now:yyyyMMdd-HHmmss}", step.DisplayLabel,
                    OperationResultKind.UserActionRequired,
                    $"Refused: {operation.DisplayName} is escalation-only and cannot run as a runbook step.",
                    [new DiagnosticFinding("E-001", DiagnosticSeverity.Error, "Escalation-only operation",
                        $"{operation.Id} may run only as a level on the repair ladder, after a diagnosis justifies it.",
                        "Use the network repair escalation, or run a diagnosis followed by the repair it recommends.")],
                    [], DateTimeOffset.Now, DateTimeOffset.Now);

                logger.Warn("Runbook step refused because the operation is escalation-only", new { step = operation.Id });
                results.Add(refusal);
                outcomes.Add(new RunbookStepOutcome(operation.Id, refusal.Kind, refusal.Summary, Failed: true, Skipped: false));
                progress?.Report(outcomes[^1]);
                if (step.StopOnFailure) { stopped = true; break; }
                continue;
            }

            // --- Conditional execution -----------------------------------------
            // Checked before the operation is reached, and failing closed: a condition that cannot be evaluated
            // skips the step rather than running it. There is nobody at the keyboard when a scheduled run makes
            // this decision, so "assume it is fine" is the one answer that must not exist.
            if (step.ConditionsToCheck.Count > 0)
            {
                var now = DateTimeOffset.Now;

                // No evaluator means the gate cannot be consulted. A step whose author asked for a condition
                // must not run because the machinery to check it is absent - that is the fail-open this whole
                // rule exists to prevent.
                if (_conditions is null)
                {
                    var refused = new OperationResult(
                        $"OP-{now:yyyyMMdd-HHmmss}", step.DisplayLabel,
                        OperationResultKind.Information,
                        "Skipped: this step declares conditions, but no condition evaluator is configured for this run.",
                        [new DiagnosticFinding("C-000", DiagnosticSeverity.Warning, "Conditions could not be checked",
                            $"The step declares {step.ConditionsToCheck.Count} condition(s), so it was skipped rather than run without them.",
                            "This is a wiring fault rather than a finding about the machine.")],
                        [], now, now);

                    logger.Warn("Conditional step skipped because no evaluator is configured", new { step = step.OperationId });
                    results.Add(refused);
                    outcomes.Add(new RunbookStepOutcome(step.OperationId, OperationResultKind.Information, refused.Summary, Failed: false, Skipped: true));
                    progress?.Report(outcomes[^1]);
                    if (step.StopOnFailure) { stopped = true; break; }
                    continue;
                }

                var evaluated = _conditions.Evaluate(step.ConditionsToCheck, now);
                if (!ConditionEvaluator.AllPassed(evaluated))
                {
                    var reason = string.Join("; ", evaluated.Where(o => !o.Passed).Select(o => o.Description));
                    logger.Info("Step skipped because a condition was not met", new { step = step.OperationId, reason });

                    var unevaluable = evaluated.Any(o => o.CouldNotEvaluate);
                    var conditional = new OperationResult(
                        $"OP-{now:yyyyMMdd-HHmmss}", step.DisplayLabel,
                        OperationResultKind.Information,
                        $"Skipped: {reason}",
                        evaluated.Select((o, i) => new DiagnosticFinding(
                            $"C-{i + 1:D2}",
                            o.CouldNotEvaluate ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info,
                            $"Condition not met: {o.Condition.Description}",
                            o.Reason,
                            o.CouldNotEvaluate ? "This check could not be completed, so the step was skipped rather than run." : null)).ToList(),
                        [], now, now);

                    results.Add(conditional);
                    // A condition that could not be evaluated is treated as a stop, because the operator asked
                    // for a gate and the gate did not answer. A condition that merely evaluated false is not.
                    outcomes.Add(new RunbookStepOutcome(step.OperationId, OperationResultKind.Information,
                        $"Skipped: {reason}", Failed: false, Skipped: true));
                    progress?.Report(outcomes[^1]);
                    if (unevaluable && step.StopOnFailure)
                    {
                        stopped = true;
                        break;
                    }
                    continue;
                }
            }

            // --- Reboot coordination ------------------------------------------
            if (step.DeferIfRebootPending && _reboots is not null)
            {
                var remaining = runbook.Steps.Skip(index)
                    .Where(s => !string.Equals(s.OperationId, step.OperationId, StringComparison.OrdinalIgnoreCase))
                    .Select(s => s.OperationId)
                    .ToList();
                if (_reboots.ShouldDeferForReboot($"run-{started:yyyyMMdd-HHmmss}", runbook.Name, remaining,
                        $"'{step.DisplayLabel}' was deferred because Windows has a restart pending."))
                {
                    var deferred = new OperationResult(
                        $"OP-{DateTimeOffset.Now:yyyyMMdd-HHmmss}", step.DisplayLabel,
                        OperationResultKind.UserActionRequired,
                        $"Deferred: '{step.DisplayLabel}' will not run until the pending restart is finished. The remaining work has been recorded.",
                        [new DiagnosticFinding("R-001", DiagnosticSeverity.Info, "Waiting for a restart",
                            "Windows has a restart queued from an earlier operation, so running this step now would not take effect.",
                            "Restart when convenient. WinTune does not schedule a restart. The next scheduled run will continue from here.")],
                        [], DateTimeOffset.Now, DateTimeOffset.Now);

                    results.Add(deferred);
                    outcomes.Add(new RunbookStepOutcome(step.OperationId, OperationResultKind.UserActionRequired,
                        deferred.Summary, Failed: false, Skipped: true));
                    progress?.Report(outcomes[^1]);
                    stopped = true;
                    break;
                }
            }

            OperationResult result;
            try
            {
                // Through the engine, not straight to the service: a scripted or scheduled run must get the
                // same preconditions, preview and verification as the cockpit. Calling the service directly
                // would make automation the path that skips the safety contract.
                result = await _engine.ExecuteAsync(operation, ct);
                results.Add(result);
                var failed = result.Kind == OperationResultKind.Failed;
                outcomes.Add(new RunbookStepOutcome(operation.Id, result.Kind, result.Summary, failed, Skipped: false));
                progress?.Report(outcomes[^1]);
                if (failed && step.StopOnFailure)
                {
                    stopped = true;
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                stopped = true;
                outcomes.Add(new RunbookStepOutcome(operation.Id, OperationResultKind.Failed, "The step was cancelled.", Failed: false, Skipped: true));
                progress?.Report(outcomes[^1]);
                break;
            }
            catch (Exception ex)
            {
                // A thrown step is recorded, not swallowed: the run continues only if the profile allows it.
                _logger.Error("Runbook step threw", ex, new { runbook = runbook.Name, step = operation.Id });
                var message = $"The step failed unexpectedly: {ex.Message}";
                results.Add(Failed(logger, operation, message));
                outcomes.Add(new RunbookStepOutcome(operation.Id, OperationResultKind.Failed, message, Failed: true, Skipped: false));
                progress?.Report(outcomes[^1]);
                if (step.StopOnFailure) break;
            }
        }

        var failedSteps = outcomes.Count(o => o.Failed);
        var skippedSteps = outcomes.Count(o => o.Skipped);
        var kind = failedSteps > 0
            ? OperationResultKind.Failed
            : stopped
                ? OperationResultKind.UserActionRequired
                : outcomes.All(o => o.Skipped)
                    ? OperationResultKind.Information
                    : OperationResultKind.Completed;

        var summary = $"Profile '{profileName}' ran {outcomes.Count(o => !o.Skipped)} step(s): {failedSteps} failed, {skippedSteps} skipped.";
        var completed = DateTimeOffset.UtcNow;
        _logger.Info("Runbook run finished", new { runbook = runbook.Name, summary, duration = completed - started });
        return new RunbookRunResult(runbook.Name, profileName, kind, summary, outcomes, results, started, completed, stopped);
    }

    /// <summary>Builds a one-step runbook, so the CLI and scheduler share the batch path for single operations.</summary>
    public static RunbookDefinition Single(string operationId, string? label = null) =>
        new(operationId, "Single operation", [new RunbookStep(operationId, StopOnFailure: true, label)]);

    /// <summary>Records that a paid step was refused, so the refusal lands in history and the report too.</summary>
    private static OperationResult Gated(JsonlLogger logger, CatalogOperation operation, string message)
    {
        var context = new OperationContext(operation.DisplayName, logger);
        context.Find(DiagnosticSeverity.Warning, "License required", message,
            "Activate a Pro or Enterprise license to include this operation in automated runs.");
        return context.Complete(OperationResultKind.UserActionRequired, message);
    }

    /// <summary>Records a step that threw, with the exception text in the audit trail.</summary>
    private static OperationResult Failed(JsonlLogger logger, CatalogOperation operation, string message)
    {
        var context = new OperationContext(operation.DisplayName, logger);
        context.Log(DiagnosticSeverity.Error, message);
        return context.Complete(OperationResultKind.Failed, message);
    }

    /// <summary>
    /// Reads a string property, tolerating being handed a non-object element. <see cref="JsonElement.TryGetProperty"/>
    /// throws when the element is a string or array rather than an object, and a step may legitimately be a
    /// bare string, so every caller goes through here instead of calling TryGetProperty directly.
    /// </summary>
    private static string? ReadString(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static OperationResult Failure(string name, string reason) =>
        new($"RUN-{DateTime.Now:yyyyMMdd-HHmmss}", name, OperationResultKind.Failed, reason,
            [new DiagnosticFinding("F-001", DiagnosticSeverity.Error, "Runbook rejected", reason, "Correct the profile and run it again.")],
            [], DateTimeOffset.Now, DateTimeOffset.Now);
}