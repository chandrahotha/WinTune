using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>One line of a maintenance checklist.</summary>
/// <remarks>
/// A checklist item names an operation, never a command. That is what makes a checklist shareable between
/// machines and auditable against the catalog, and it is why there is no place in this record to put a script.
/// </remarks>
public sealed record ChecklistItem(
    string OperationId,
    string Note = "",
    bool Required = true,
    bool Done = false,
    string? Outcome = null,
    DateTimeOffset? CompletedUtc = null);

/// <summary>A reusable checklist for a kind of visit.</summary>
public sealed record MaintenanceChecklist(
    string Name,
    string Description,
    IReadOnlyList<ChecklistItem> Items,
    DateTimeOffset CreatedUtc = default)
{
    public int Total => Items.Count;
    public int Done => Items.Count(i => i.Done);
    public int RequiredOutstanding => Items.Count(i => i.Required && !i.Done);
    public bool IsComplete => RequiredOutstanding == 0;
    public double Progress => Total == 0 ? 0 : (double)Done / Total;

    public string Summary => Total == 0
        ? $"'{Name}' is empty."
        : IsComplete
            ? $"'{Name}' complete: {Done} of {Total} done."
            : $"'{Name}': {Done} of {Total} done, {RequiredOutstanding} required item(s) outstanding.";

    /// <summary>
    /// How this checklist would be described in a sentence.
    /// </summary>
    /// <remarks>
    /// The progress fraction is used for ordering and display only. It is not a score, and no text here calls it
    /// one - a checklist percentage is a count of ticks against a list the technician wrote, which says nothing
    /// about the machine's condition.
    /// </remarks>
    public string Render()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"CHECKLIST: {Name}");
        if (!string.IsNullOrWhiteSpace(Description)) sb.AppendLine(Description);
        sb.AppendLine();
        foreach (var item in Items)
        {
            var mark = item.Done ? "x" : item.Required ? " " : "-";
            var optional = item.Required ? "" : " (optional)";
            var outcome = item.Outcome is null ? "" : $" -> {item.Outcome}";
            sb.AppendLine($"  [{mark}] {item.OperationId}{optional}{outcome}");
            if (!string.IsNullOrWhiteSpace(item.Note)) sb.AppendLine($"        {item.Note}");
        }
        sb.AppendLine();
        sb.AppendLine(Summary);
        return sb.ToString();
    }
}

/// <summary>One file attached to an incident.</summary>
public sealed record IncidentAttachment(string Name, string StoredPath, long Bytes, string Sha256);

/// <summary>An incident: what was observed, what was attached, what was done.</summary>
public sealed record IncidentRecord(
    string Reference,
    string Title,
    string MachineLabel,
    DateTimeOffset OpenedUtc,
    IReadOnlyList<string> OperationIds,
    IReadOnlyList<IncidentAttachment> Attachments,
    string Notes = "")
{
    public string Summary => $"{Reference} on {MachineLabel}: {OperationIds.Count} operation(s), {Attachments.Count} attachment(s).";
}

/// <summary>
/// Maintenance checklists and incident attachments.
/// </summary>
/// <remarks>
/// <para>
/// Attachments are copied in, not referenced. A support ticket that points at C:\Users\...\Desktop\screenshot.png
/// is worthless three weeks later, and pointing at a file the user chose is how a customer's personal directory
/// ends up in a bundle somebody emails around.
/// </para>
/// <para>
/// What may be attached is bounded by extension, and the limit is stated rather than assumed: this is a
/// convenience for evidence a technician already has, not a general file-ingestion surface. Executable content is
/// refused outright.
/// </para>
/// </remarks>
public sealed class IncidentService
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".json", ".csv", ".xml", ".md", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".zip"
    };

    private readonly string _checklistsFile;
    private readonly string _incidentsDirectory;
    private readonly JsonlLogger _logger;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public IncidentService(string appDataRoot, JsonlLogger logger)
    {
        _logger = logger;
        _checklistsFile = Path.Combine(appDataRoot, "checklists.json");
        _incidentsDirectory = Path.Combine(appDataRoot, "incidents");
    }

    public string ChecklistsFile => _checklistsFile;

    // --- Checklists ---------------------------------------------------------

    public (IReadOnlyList<MaintenanceChecklist> Checklists, bool ReadFailed) ReadChecklists()
    {
        if (!File.Exists(_checklistsFile)) return ([], false);
        try
        {
            return (JsonSerializer.Deserialize<List<MaintenanceChecklist>>(File.ReadAllText(_checklistsFile), Json) ?? [], false);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            _logger.Error("Checklist file could not be read", ex);
            return ([], true);
        }
    }

    /// <summary>Saves a checklist, validating every operation against the catalog and against governance.</summary>
    public OperationResult SaveChecklist(
        string name,
        string description,
        IReadOnlyList<ChecklistItem> items,
        OperationCatalog catalog,
        OperationGovernanceService governance,
        OperationContext ctx)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(governance);
        ArgumentNullException.ThrowIfNull(ctx);

        if (string.IsNullOrWhiteSpace(name)) return ctx.Complete(OperationResultKind.Failed, "A checklist name is required.");
        if (items.Count == 0) return ctx.Complete(OperationResultKind.Failed, "A checklist needs at least one item.");

        var unknown = items.Select(i => i.OperationId).Where(id => !catalog.TryGet(id, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (unknown.Count > 0)
        {
            return ctx.Complete(OperationResultKind.Failed, $"Not saved: unknown operation(s): {string.Join(", ", unknown)}.");
        }

        // Governance is applied here rather than at run time, so a checklist that the organization does not permit
        // is refused where it can be fixed instead of half way through a visit.
        var problems = governance.Current.Validate(items.Select(i => i.OperationId), catalog);
        if (problems.Count > 0)
        {
            foreach (var p in problems) ctx.Log(DiagnosticSeverity.Error, "Not saved: " + p);
            return ctx.Complete(OperationResultKind.Failed,
                $"Not saved: {problems.Count} governance or ordering problem(s). See above.");
        }

        var (checklists, failed) = ReadChecklists();
        if (failed) return ctx.Complete(OperationResultKind.Failed, "The checklist file could not be read, so nothing was written.");

        var list = checklists.ToList();
        var checklist = new MaintenanceChecklist(name, description, items.ToList(), DateTimeOffset.UtcNow);
        var index = list.FindIndex(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) list[index] = checklist;
        else list.Add(checklist);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_checklistsFile)!);
            File.WriteAllText(_checklistsFile, JsonSerializer.Serialize(list, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Error("Checklist file could not be written", ex);
            return ctx.Complete(OperationResultKind.Failed, $"The checklist could not be written: {ex.Message}");
        }

        ctx.Log(DiagnosticSeverity.Success, checklist.Summary);
        return ctx.Complete(OperationResultKind.Completed, $"Checklist '{name}' saved with {checklist.Total} item(s).");
    }

    /// <summary>Records the outcome of one checklist item.</summary>
    public OperationResult RecordItem(string checklistName, string operationId, string outcome, OperationContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var (checklists, failed) = ReadChecklists();
        if (failed) return ctx.Complete(OperationResultKind.Failed, "The checklist file could not be read.");

        var list = checklists.ToList();
        var index = list.FindIndex(c => string.Equals(c.Name, checklistName, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return ctx.Complete(OperationResultKind.Failed, $"No checklist called '{checklistName}'.");

        var items = list[index].Items.ToList();
        var itemIndex = items.FindIndex(i => string.Equals(i.OperationId, operationId, StringComparison.OrdinalIgnoreCase));
        if (itemIndex < 0) return ctx.Complete(OperationResultKind.Failed, $"'{checklistName}' has no item for {operationId}.");

        items[itemIndex] = items[itemIndex] with { Done = true, Outcome = outcome, CompletedUtc = DateTimeOffset.UtcNow };
        list[index] = list[index] with { Items = items };

        try
        {
            File.WriteAllText(_checklistsFile, JsonSerializer.Serialize(list, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ctx.Complete(OperationResultKind.Failed, $"The outcome could not be saved: {ex.Message}");
        }

        ctx.Log(DiagnosticSeverity.Success, list[index].Summary);
        return ctx.Complete(OperationResultKind.Completed, list[index].Summary);
    }

    /// <summary>Reports checklists and open incidents.</summary>
    public async Task<OperationResult> ReportAsync(OperationContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var (checklists, failed) = ReadChecklists();
        if (failed)
        {
            ctx.Log(DiagnosticSeverity.Error, "The checklist file could not be read. Nothing is shown below.");
            return ctx.Complete(OperationResultKind.Failed, "The checklist file could not be read.");
        }

        if (checklists.Count == 0)
        {
            ctx.Log(DiagnosticSeverity.Info, "No checklists are saved.");
        }
        else
        {
            foreach (var checklist in checklists.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
            {
                ctx.Log(checklist.IsComplete ? DiagnosticSeverity.Success : DiagnosticSeverity.Info, checklist.Summary);
            }
        }

        var incidents = ReadIncidents();
        ctx.Log(DiagnosticSeverity.Info, incidents.Count == 0
            ? "No incidents recorded."
            : $"{incidents.Count} incident(s) recorded, {incidents.Sum(i => i.Attachments.Count)} attachment(s) in total.");

        ctx.Log(DiagnosticSeverity.Info,
            "Checklist progress counts ticks against a list the technician wrote. It is not a machine condition and not a score.");

        return ctx.Complete(OperationResultKind.Information,
            $"{checklists.Count} checklist(s), {incidents.Count} incident(s).");
    }

    // --- Incidents and attachments ------------------------------------------

    public IReadOnlyList<IncidentRecord> ReadIncidents()
    {
        if (!Directory.Exists(_incidentsDirectory)) return [];
        return Directory.GetFiles(_incidentsDirectory, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Select(f =>
            {
                try { return JsonSerializer.Deserialize<IncidentRecord>(File.ReadAllText(f), Json); }
                catch (JsonException) { return null; }
            })
            .Where(i => i is not null)
            .Select(i => i!)
            .ToList();
    }

    /// <summary>
    /// Copies an evidence file into the incident store.
    /// </summary>
    /// <remarks>
    /// Copied rather than referenced: a ticket pointing at a path on the customer's desktop is worthless in three
    /// weeks. The extension allowlist bounds what can enter, and an executable is refused outright rather than
    /// stored and left alone - a support bundle is a file people send around, and it should not carry anything
    /// that runs.
    /// </remarks>
    public async Task<OperationResult> Attach(string incidentReference, string sourcePath, OperationContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        if (!File.Exists(sourcePath))
        {
            return ctx.Complete(OperationResultKind.Failed, $"No such file: {sourcePath}");
        }

        var extension = Path.GetExtension(sourcePath);
        if (!AllowedExtensions.Contains(extension))
        {
            var accepted = string.Join(", ", AllowedExtensions.OrderBy(e => e, StringComparer.OrdinalIgnoreCase));
            return ctx.Complete(OperationResultKind.Failed,
                $"'{extension}' files are not accepted as incident attachments. "
                + "Executable and script content is refused; accepted types are " + accepted + ".");
        }

        try
        {
            var incidentDirectory = Path.Combine(_incidentsDirectory, Sanitise(incidentReference));
            Directory.CreateDirectory(incidentDirectory);

            // Named by content hash: the same evidence attached twice does not become two files, and the name
            // says what it is without revealing where it came from.
            var bytes = File.ReadAllBytes(sourcePath);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            var stored = Path.Combine(incidentDirectory, $"{hash[..16]}{extension.ToLowerInvariant()}");

            if (!File.Exists(stored)) await File.WriteAllBytesAsync(stored, bytes, ct);

            ctx.Log(DiagnosticSeverity.Success,
                $"Attached {Path.GetFileName(sourcePath)} as {Path.GetFileName(stored)} ({bytes.Length} bytes, sha256 {hash[..16]}).");
            ctx.Log(DiagnosticSeverity.Info, "The file was copied into the incident store, not referenced. The original is untouched.");

            return ctx.Complete(OperationResultKind.Completed, "Attachment copied into the incident store.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Error("Attachment could not be stored", ex, new { incidentReference });
            return ctx.Complete(OperationResultKind.Failed, $"The attachment could not be stored: {ex.Message}");
        }
    }

    private static string Sanitise(string reference)
    {
        var cleaned = new string((reference ?? string.Empty)
            .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim('.', ' ');
        return cleaned.Length > 0 ? cleaned : "incident";
    }
}