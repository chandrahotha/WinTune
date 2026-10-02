using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// The previews for application lifecycle operations.
/// </summary>
/// <remarks>
/// The uninstall preview exists because the engine refuses to run a destructive operation that cannot say what it
/// would change. It is more than a formality here: an uninstall command is an opaque string registered by a third
/// party, so the only way for a user to know what is about to run is to be shown it.
/// <para>
/// The preview enumerates every target, shows the exact command, and states plainly that leftover data is
/// <b>not</b> removed and that the operation cannot be undone. It never promises more than the operation does.
/// </para>
/// </remarks>
public sealed class AppPreviewService
{
    private readonly AppUninstallService _uninstall;
    private readonly AppInventoryService _inventory;
    private readonly AppSelectionService _selection;

    public AppPreviewService(AppUninstallService uninstall, AppInventoryService inventory, AppSelectionService selection)
    {
        _uninstall = uninstall;
        _inventory = inventory;
        _selection = selection;
    }

    /// <summary>Registers the application lifecycle previews.</summary>
    public void RegisterAll(ContractRegistry contracts)
    {
        ArgumentNullException.ThrowIfNull(contracts);
        contracts.RegisterPreview("app-uninstall", PreviewUninstallAsync);
    }

    /// <summary>
    /// Shows exactly which programs would be uninstalled, with what command, and what would be left behind.
    /// </summary>
    public async Task<OperationPreview> PreviewUninstallAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var inventory = await _inventory.ReadAsync(ct);
        var (selections, readFailed) = _selection.Read();

        if (readFailed)
        {
            // The preview refuses to describe an uninstall it cannot describe. Showing an empty preview would
            // read as "nothing to do" and let the operation proceed on a list nobody can see.
            return new OperationPreview([], [new DiagnosticFinding(
                "PRE-029", DiagnosticSeverity.Error, "The removal list could not be read",
                "The saved selection of programs to remove is unreadable, so this preview cannot say what would be uninstalled.",
                "Delete or repair app-removals.json under %LOCALAPPDATA%\\WinTune, then try again.")]);
        }

        var selectedNames = selections.Select(s => s.Name).ToList();
        var nominated = inventory.Apps
            .Where(a => selectedNames.Any(n => n.Equals(a.Name, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var items = new List<PreviewItem>();
        var notes = new List<DiagnosticFinding>();

        var byName = nominated.ToDictionary(a => a.Name, a => a, StringComparer.OrdinalIgnoreCase);

        // Names that were nominated but did not resolve to anything installed are called out individually.
        // Silently dropping them would make a plan look complete when part of it was not.
        foreach (var name in selectedNames.Where(n => !nominated.Any(a => a.Name.Equals(n, StringComparison.OrdinalIgnoreCase))))
        {
            notes.Add(new DiagnosticFinding(
                "PRE-030", DiagnosticSeverity.Warning, $"Not installed: {name}",
                $"'{name}' is on the removal list but no installed program matched it. Nothing will be done for it.",
                "Check the spelling, or remove it from the list."));
        }

        var matched = 0;
        foreach (var app in nominated)
        {
            var command = AppUninstallService.SelectCommand(app);
            if (command is null)
            {
                notes.Add(new DiagnosticFinding(
                    "PRE-031", DiagnosticSeverity.Warning, $"No uninstall command: {app.Name}",
                    $"'{app.Name}' is installed but recorded no uninstall command. WinTune will not guess at a removal method for it.",
                    "Remove it through Windows Settings instead."));
                continue;
            }

            matched++;
            items.Add(new PreviewItem(
                $"Uninstall {app.Name} {app.Version}",
                command,
                app.SizeBytes,
                1));
        }

        notes.Add(new DiagnosticFinding(
            "PRE-032", DiagnosticSeverity.Error, "This cannot be undone",
            $"{matched} program(s) would be uninstalled. Windows offers no way to restore the files, settings and registry entries an uninstaller removes.",
            "Reinstall the program if you need it back. There is no restore point for this."));

        notes.Add(new DiagnosticFinding(
            "PRE-033", DiagnosticSeverity.Info, "Leftover data is not removed",
            "Data the program left in its own folders is reported afterwards but is not deleted. No uninstaller reliably distinguishes configuration from content, and deleting it automatically is how a removal destroys something the user wanted.",
            "Review the leftover paths in the result and remove any of them yourself if you are sure."));

        notes.Add(new DiagnosticFinding(
            "PRE-034", DiagnosticSeverity.Info, "Each program runs its own uninstaller",
            "These are third-party commands run with administrator rights. WinTune does not implement uninstall logic; it runs what the program registered.",
            "A program may show its own interface, or require the application to be closed first."));

        return new OperationPreview(items, notes);
    }
}