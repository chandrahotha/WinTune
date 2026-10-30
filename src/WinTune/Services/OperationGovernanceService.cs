using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>What a template or runbook may contain, on this machine.</summary>
/// <remarks>
/// An approved library is only meaningful in both directions: what an organization has blessed, and what it has
/// forbidden. A list of approved operations with no exclusion list still permits anything not on it, which is how
/// an allowlist becomes decorative.
/// </remarks>
public sealed record OperationGovernance
{
    /// <summary>Operations that have been reviewed and approved for unattended or repeated use.</summary>
    public IReadOnlyList<string> Approved { get; init; } = [];

    /// <summary>
    /// Operations that are never to be run here, whatever a template or runbook says.
    /// </summary>
    /// <remarks>
    /// Exclusions win. An operation in both lists is excluded, because a governance list that can be defeated by
    /// adding the operation to a second list is not a control.
    /// </remarks>
    public IReadOnlyList<string> Excluded { get; init; } = [];

    /// <summary>
    /// When true, only approved operations may run, from any entry point.
    /// </summary>

    /// <remarks>
    /// Off by default. Turning it on makes an empty approved list mean "nothing is permitted", which is the
    /// correct reading of an allowlist but a surprising one to switch on by accident - so it is stated rather
    /// than inferred. The engine enforces it, so a cockpit click, a CLI run, a runbook and a scheduled task all
    /// obey the same list.
    /// </remarks>
    public bool RestrictToApproved { get; init; }

    /// <summary>Operations that exist in the catalog and are not excluded.</summary>
    public bool IsAvailable(string operationId, OperationCatalog catalog)
    {
        if (IsExcluded(operationId)) return false;
        if (RestrictToApproved && !IsApproved(operationId)) return false;
        return catalog.TryGet(operationId, out _);
    }

    public bool IsExcluded(string operationId) =>
        Excluded.Contains(operationId, StringComparer.OrdinalIgnoreCase);

    public bool IsApproved(string operationId) =>
        Approved.Contains(operationId, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Checks a whole template at once.
    /// </summary>
    /// <remarks>
    /// Every problem is reported, not just the first. A template with three forbidden operations should not
    /// require three separate rounds of editing to discover.
    /// </remarks>
    public IReadOnlyList<string> Validate(IEnumerable<string> operationIds, OperationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(operationIds);
        ArgumentNullException.ThrowIfNull(catalog);

        var problems = new List<string>();

        foreach (var id in operationIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!catalog.TryGet(id, out _))
            {
                problems.Add($"{id}: not an operation in this build.");
                continue;
            }
            if (IsExcluded(id)) problems.Add($"{id}: excluded by this machine's governance list.");
            else if (RestrictToApproved && !IsApproved(id)) problems.Add($"{id}: not on the approved list and governance restricts use to approved operations.");
        }

        var violations = RecoveryService.FindViolations(operationIds.ToList());
        foreach (var v in violations) problems.Add($"{v.FromOperationId} before {v.ToOperationId}: {v.Reason}");

        return problems;
    }

    public int ApprovedCount => Approved.Count;
    public int ExcludedCount => Excluded.Count;
}

/// <summary>
/// The approved operation library and organization exclusions.
/// </summary>
/// <remarks>
/// Purely local files. There is no organization server and no policy fetch, which means governance here is
/// enforceable only by the machine's owner - which is honest for a local-first product and is stated rather than
/// dressed up as central control.
/// </remarks>
public sealed class OperationGovernanceService
{
    private const string GovernanceKind = "operation-governance";

    private readonly string _file;
    private readonly JsonlLogger _logger;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public OperationGovernanceService(string appDataRoot, JsonlLogger logger)
    {
        _logger = logger;
        _file = Path.Combine(appDataRoot, "operation-governance.json");
    }

    public string GovernanceFile => _file;

    public OperationGovernance Current { get; private set; } = new();

    /// <summary>Loads the list. An unreadable file leaves governance empty and reports the failure.</summary>
    /// <remarks>
    /// Empty is the safe direction here: with RestrictToApproved off, an unreadable governance file means nothing
    /// is excluded and nothing is approved. The caller is told, because a governance list that silently stopped
    /// applying is the failure this whole feature exists to prevent.
    /// </remarks>
    public bool Load(OperationContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var read = JsonStore.Read<OperationGovernance>(_file, GovernanceKind);

        switch (read.Status)
        {
            case StoreStatus.Ok:
                Current = read.Value!;
                ctx.Log(DiagnosticSeverity.Success,
                    $"Governance loaded: {Current.ApprovedCount} approved, {Current.ExcludedCount} excluded"
                    + (Current.RestrictToApproved ? ", restricted to approved operations only." : "."));
                return true;

            case StoreStatus.Missing:
                Current = new OperationGovernance();
                ctx.Log(DiagnosticSeverity.Info, "No governance list exists yet: nothing is approved, nothing is excluded, and all catalog operations are available.");
                return true;

            default:
                _logger.Error("Governance list could not be read", new InvalidDataException(read.Describe(_file)));
                Current = new OperationGovernance();
                ctx.Log(DiagnosticSeverity.Error,
                    $"The governance list could not be read ({read.Status.ToString().ToLowerInvariant()}: {read.Detail}). "
                    + "Nothing is currently approved or excluded, which is not the same as no governance: "
                    + "a template using an excluded operation will be accepted until this is fixed.");
                return false;
        }
    }

    public OperationResult Save(OperationGovernance governance, OperationCatalog catalog, OperationContext ctx)
    {
        ArgumentNullException.ThrowIfNull(governance);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(ctx);

        var unknown = governance.Approved.Concat(governance.Excluded)
            .Where(id => !catalog.TryGet(id, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (unknown.Count > 0)
        {
            // Refused rather than silently dropped: quietly discarding an entry someone wrote is how a governance
            // list stops matching what the owner believes it says.
            ctx.Log(DiagnosticSeverity.Error, "Not saved, these are not operations in this build: " + string.Join(", ", unknown));
            return ctx.Complete(OperationResultKind.Failed, $"Not saved: unknown operation(s): {string.Join(", ", unknown)}.");
        }

        try
        {
            JsonStore.Write(_file, governance, GovernanceKind);
            JsonStore.ClearBackup(_file);
            Current = governance;
            ctx.Log(DiagnosticSeverity.Success,
                $"Saved: {governance.ApprovedCount} approved, {governance.ExcludedCount} excluded"
                + (governance.RestrictToApproved ? ", restricted to approved only." : "."));
            return ctx.Complete(OperationResultKind.Completed, "Governance list saved.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Error("Governance list could not be written", ex);
            return ctx.Complete(OperationResultKind.Failed, $"The governance list could not be written: {ex.Message}");
        }
    }

    /// <summary>Reports the governance list and what it permits.</summary>
    public Task<OperationResult> ReportAsync(OperationContext ctx, OperationCatalog catalog, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(catalog);

        ctx.Log(Current.ApprovedCount == 0 ? DiagnosticSeverity.Info : DiagnosticSeverity.Success,
            $"{Current.ApprovedCount} approved operation(s): {Describe(Current.Approved)}");
        ctx.Log(Current.ExcludedCount == 0 ? DiagnosticSeverity.Info : DiagnosticSeverity.Warning,
            $"{Current.ExcludedCount} excluded operation(s): {Describe(Current.Excluded)}");

        ctx.Log(Current.RestrictToApproved ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info,
            Current.RestrictToApproved
                ? "Only approved operations may run, from the cockpit, CLI, a runbook or a scheduled task."
                : "Approved operations are recorded but not enforced: any non-excluded catalog operation may still be used.");

        // The point of stating the enforcement state is that an owner who believes they have locked an
        // organization down may not have.
        if (Current.ApprovedCount > 0 && !Current.RestrictToApproved)
        {
            ctx.Find(DiagnosticSeverity.Warning, "The approved list is recorded but not enforced",
                "Governance does not restrict use to approved operations, so an unapproved but non-excluded operation is still permitted.",
                "Set RestrictToApproved if the approved list is meant to be the boundary.");
        }

        ctx.Log(DiagnosticSeverity.Info,
            "This list is enforced by this machine only. There is no central policy service and nothing fetches it.");

        var summary = $"Governance: {Current.ApprovedCount} approved, {Current.ExcludedCount} excluded, "
            + (Current.RestrictToApproved ? "restricted to approved." : "not restricting to approved.");
        return Task.FromResult(ctx.Complete(OperationResultKind.Information, summary));
    }

    private static string Describe(IReadOnlyList<string> ids) =>
        ids.Count == 0 ? "none" : string.Join(", ", ids.OrderBy(i => i, StringComparer.OrdinalIgnoreCase));
}