using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// Named machines and reusable maintenance templates.
/// </summary>
/// <remarks>
/// <para>
/// This is the local substrate for multi-machine work, and it is deliberately local. A technician who maintains
/// forty machines should be able to label them and apply a standard visit without WinTune talking to anything -
/// no account, no sync, no server. Everything here is a file under the app data root that can be copied onto a
/// USB stick and used on a machine with no network.
/// </para>
/// <para>
/// Labels are free text chosen by the technician, so they are never resolved to anything. A label is for reading
/// back in a list; it cannot select an operation, reach a file, or be passed to a command line. That separation
/// is what lets this feature exist without opening the reflection path the operation catalog exists to close.
/// </para>
/// </remarks>
public sealed class MachineProfileService
{
    private readonly string _profilesFile;
    private readonly string _templatesFile;
    private readonly JsonlLogger _logger;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public MachineProfileService(string appDataRoot, JsonlLogger logger)
    {
        _logger = logger;
        _profilesFile = Path.Combine(appDataRoot, "machines.json");
        _templatesFile = Path.Combine(appDataRoot, "maintenance-templates.json");
    }

    public string ProfilesFile => _profilesFile;
    public string TemplatesFile => _templatesFile;

    /// <summary>
    /// Where exported snapshots live. Fixed rather than supplied, so no caller can redirect the directory fleet
    /// aggregation reads - the same reasoning that keeps verification off a caller-supplied path.
    /// </summary>
    public string ProfilesFolder => Path.GetDirectoryName(_profilesFile)!;

    // --- Machines -----------------------------------------------------------

    /// <summary>A machine as the technician labelled it.</summary>
    public sealed record MachineProfile(
        string Label,
        string Notes = "",
        string? Client = null,
        DateTimeOffset RecordedUtc = default)
    {
        /// <summary>
        /// True when the label contains something that must never reach a command line.
        /// </summary>
        /// <remarks>
        /// Labels are stored and displayed, never executed, so this is a warning rather than a block. It exists so
        /// that if a future feature is added which does pass a label somewhere, the dangerous ones are already
        /// visible in one place rather than discovered in a shell.
        /// </remarks>
        public bool ContainsShellMetacharacter =>
            Label.AsSpan().IndexOfAny("&|;<>()$`\"'*?[]{}!#~%^\\") >= 0;
    }

    /// <summary>Reads the machine list. A corrupt file is reported rather than treated as empty.</summary>
    public (IReadOnlyList<MachineProfile> Machines, bool ReadFailed) ReadMachines()
    {
        if (!File.Exists(_profilesFile)) return ([], false);
        try
        {
            var machines = JsonSerializer.Deserialize<List<MachineProfile>>(File.ReadAllText(_profilesFile), Json);
            return (machines ?? [], false);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            _logger.Error("Machine list could not be read", ex);
            return ([], true);
        }
    }

    /// <summary>Records a machine label. Re-labelling the same name updates rather than duplicates it.</summary>
    public OperationResult RecordMachine(string label, string notes, string? client, OperationContext ctx)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return ctx.Complete(OperationResultKind.Failed, "A machine label is required.");
        }

        // Not enforced, but surfaced, because a label containing a shell metacharacter is almost always a typo
        // and this is the one place it can be noticed cheaply.
        if (new MachineProfile(label).ContainsShellMetacharacter)
        {
            ctx.Log(DiagnosticSeverity.Warning,
                $"The label '{label}' contains a character that is special to a command line. Labels are only ever displayed, "
                + "so nothing is affected here, but if a label is ever reused as an identifier this is worth knowing.");
        }

        var (machines, failed) = ReadMachines();
        if (failed)
        {
            ctx.Log(DiagnosticSeverity.Error, "The machine list could not be read, so nothing was written. Fix or remove the file first.");
            return ctx.Complete(OperationResultKind.Failed, "The machine list could not be read, so nothing was written.");
        }

        var list = machines.ToList();
        var index = list.FindIndex(m => string.Equals(m.Label, label, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            list[index] = list[index] with { Notes = notes, Client = client, RecordedUtc = DateTimeOffset.UtcNow };
            ctx.Log(DiagnosticSeverity.Info, $"Machine '{label}' updated.");
        }
        else
        {
            list.Add(new MachineProfile(label, notes, client, DateTimeOffset.UtcNow));
            ctx.Log(DiagnosticSeverity.Success, $"Machine '{label}' recorded.");
        }

        Write(_profilesFile, list);
        return ctx.Complete(OperationResultKind.Completed, $"{list.Count} machine(s) on record.");
    }

    // --- Templates ----------------------------------------------------------

    /// <summary>A reusable, named sequence of catalog operations.</summary>
    /// <remarks>
    /// Steps carry catalog ids only. There is deliberately no place to put a command line, a script, a path or a
    /// payload - a template is a selection from what this build already offers, not a way to introduce something
    /// new. That is what lets templates be shared between machines without becoming an execution vector.
    /// </remarks>
    public sealed record MaintenanceTemplate(
        string Name,
        string Description,
        IReadOnlyList<string> OperationIds,
        DateTimeOffset CreatedUtc = default)
    {
        public int StepCount => OperationIds.Count;

        public string Summary => StepCount == 0
            ? $"'{Name}' contains no steps."
            : $"'{Name}': {StepCount} step(s) - {string.Join(", ", OperationIds)}";
    }

    public (IReadOnlyList<MaintenanceTemplate> Templates, bool ReadFailed) ReadTemplates()
    {
        if (!File.Exists(_templatesFile)) return ([], false);
        try
        {
            var templates = JsonSerializer.Deserialize<List<MaintenanceTemplate>>(File.ReadAllText(_templatesFile), Json);
            return (templates ?? [], false);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            _logger.Error("Template list could not be read", ex);
            return ([], true);
        }
    }

    /// <summary>
    /// Saves a template, rejecting unknown operations and conflicting orders before anything is stored.
    /// </summary>
    /// <remarks>
    /// Validating at save time rather than at run time means a template that is wrong is wrong where it can be
    /// fixed, instead of failing on a client's machine during a visit.
    /// </remarks>
    public OperationResult SaveTemplate(string name, string description, IReadOnlyList<string> operationIds,
        OperationCatalog catalog, OperationContext ctx)
    {
        if (string.IsNullOrWhiteSpace(name)) return ctx.Complete(OperationResultKind.Failed, "A template name is required.");
        if (operationIds is null || operationIds.Count == 0)
        {
            return ctx.Complete(OperationResultKind.Failed, "A template needs at least one operation.");
        }

        var unknown = operationIds.Where(id => !catalog.TryGet(id, out _)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (unknown.Count > 0)
        {
            ctx.Log(DiagnosticSeverity.Error, "Not saved: these operations do not exist in this build: " + string.Join(", ", unknown));
            return ctx.Complete(OperationResultKind.Failed, $"Not saved: unknown operation(s): {string.Join(", ", unknown)}.");
        }

        var violations = RecoveryService.FindViolations(operationIds);
        if (violations.Count > 0)
        {
            foreach (var v in violations) ctx.Log(DiagnosticSeverity.Error, "Ordering conflict: " + v.Statement);
            return ctx.Complete(OperationResultKind.Failed,
                $"Not saved: {violations.Count} ordering conflict(s). Fix the order and save again.");
        }

        var (templates, failed) = ReadTemplates();
        if (failed)
        {
            return ctx.Complete(OperationResultKind.Failed, "The template list could not be read, so nothing was written.");
        }

        var list = templates.ToList();
        var template = new MaintenanceTemplate(name, description, operationIds.ToList(), DateTimeOffset.UtcNow);
        var index = list.FindIndex(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

        if (index >= 0)
        {
            list[index] = template;
            ctx.Log(DiagnosticSeverity.Info, $"Template '{name}' replaced. Existing runs are unaffected.");
        }
        else
        {
            list.Add(template);
            ctx.Log(DiagnosticSeverity.Success, template.Summary);
        }

        Write(_templatesFile, list);
        return ctx.Complete(OperationResultKind.Completed, $"Template '{name}' saved with {template.StepCount} step(s).");
    }

    /// <summary>Reports machines and templates without changing anything.</summary>
    public Task<OperationResult> InventoryAsync(OperationContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var (machines, machinesFailed) = ReadMachines();
        var (templates, templatesFailed) = ReadTemplates();

        if (machinesFailed)
        {
            ctx.Log(DiagnosticSeverity.Error, "The machine list could not be read. The list below is not what is on record.");
        }
        else if (machines.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Info, "No machines are on record yet.");
        }
        else
        {
            foreach (var machine in machines.OrderBy(m => m.Label, StringComparer.OrdinalIgnoreCase))
            {
                ctx.Log(DiagnosticSeverity.Info,
                    $"{machine.Label}{(string.IsNullOrWhiteSpace(machine.Client) ? "" : $" [{machine.Client}]")}"
                    + (string.IsNullOrWhiteSpace(machine.Notes) ? "" : $" - {machine.Notes}"));
            }
        }

        if (templatesFailed)
        {
            ctx.Log(DiagnosticSeverity.Error, "The template list could not be read. The list below is not what is on record.");
        }
        else if (templates.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Info, "No maintenance templates are saved yet.");
        }
        else
        {
            foreach (var template in templates.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
            {
                ctx.Log(DiagnosticSeverity.Info, template.Summary);
            }
        }

        ctx.Log(DiagnosticSeverity.Info,
            "Templates name catalog operations only. There is nowhere in a template to put a command, a script or a path.");

        var parts = new List<string>();
        if (!machinesFailed) parts.Add($"{machines.Count} machine(s)");
        if (!templatesFailed) parts.Add($"{templates.Count} template(s)");

        var summary = parts.Count == 0
            ? "Nothing could be read."
            : string.Join(", ", parts) + " on record.";

        var failed = machinesFailed || templatesFailed;
        return Task.FromResult(ctx.Complete(failed ? OperationResultKind.UserActionRequired : OperationResultKind.Information, summary));
    }

    private void Write<T>(string file, List<T> items)
    {
        var directory = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(file, JsonSerializer.Serialize(items, Json));
    }
}