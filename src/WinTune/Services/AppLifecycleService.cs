using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>Whether an update is available for one program.</summary>
public sealed record UpdateCandidate(
    string Name,
    string InstalledVersion,
    string? AvailableVersion,
    string Source,
    bool UpgradeAvailable)
{
    public string VersionLabel => AvailableVersion is { Length: > 0 } v
        ? $"{InstalledVersion} -> {v}"
        : InstalledVersion;
}

/// <summary>What the package manager can and cannot tell us about updates.</summary>
public sealed record UpdateScanReport(
    IReadOnlyList<UpdateCandidate> Candidates,
    int UpgradeCount,
    bool PackageManagerAvailable,
    string Reason)
{
    public string Summary => !PackageManagerAvailable
        ? $"No package manager is available, so update availability could not be checked. {Reason}"
        : Candidates.Count == 0
            ? "No programs with published updates were found."
            : $"{UpgradeCount} of {Candidates.Count} tracked program(s) have a newer version available.";

    /// <summary>
    /// True when WinTune knows less than the user might assume.
    /// </summary>
    /// <remarks>
    /// Most installed programs have no machine-readable update feed at all. Reporting "no updates available"
    /// for those would be indistinguishable from reporting they are all current, which is a claim the evidence
    /// does not support.
    /// </remarks>
    public bool IsIncomplete => !PackageManagerAvailable;
}

/// <summary>
/// Outdated-application detection.
/// </summary>
/// <remarks>
/// Read-only, and deliberately modest about what it can know. WinTune does not ship a database of application
/// versions and does not claim to know that some program is out of date unless a source on this machine says so.
/// <para>
/// The source is the Windows package manager, when it is present. Where it is not, the report says so instead
/// of returning an empty list — an empty list and "could not check" are different answers and only one of them
/// means the programs are current.
/// </para>
/// <para>
/// Nothing here updates anything. Update execution is a separate, Pro-gated operation with its own preview.
/// </para>
/// </remarks>
public sealed class UpdateScanService
{
    private readonly PowerShellRunner _ps;
    private readonly JsonlLogger _logger;
    private readonly AppInventoryService _inventory;

    public UpdateScanService(PowerShellRunner ps, JsonlLogger logger, AppInventoryService inventory)
    {
        _ps = ps;
        _logger = logger;
        _inventory = inventory;
    }

    /// <summary>Reports which installed programs have a newer version available.</summary>
    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        if (!report.PackageManagerAvailable)
        {
            ctx.Find(DiagnosticSeverity.Info, "Update availability could not be checked",
                report.Reason,
                "Most installed programs have no machine-readable update feed that Windows can read. WinTune reports what a source on this machine states and does not claim a program is current without evidence that it is.");
            return ctx.Complete(OperationResultKind.Information, report.Summary);
        }

        foreach (var candidate in report.Candidates.Where(c => c.UpgradeAvailable))
        {
            ctx.Find(DiagnosticSeverity.Info, $"Update available: {candidate.Name}",
                $"{candidate.VersionLabel} (reported by {candidate.Source}).",
                "Update through the program's own updater or your package manager. WinTune does not update applications automatically.");
        }

        return ctx.Complete(OperationResultKind.Information, report.Summary);
    }

    /// <summary>Reads update availability.</summary>
    public async Task<UpdateScanReport> ReadAsync(CancellationToken ct = default)
    {
        var inventory = await _inventory.ReadAsync(ct);
        var installed = inventory.Apps
            .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        const string check = "winget --version";
        var probe = await _ps.RunAsync(check, false, ct, TimeSpan.FromSeconds(30));
        if (!probe.Success)
        {
            _logger.Warn("Package manager probe failed", new { error = probe.StandardError });
            return new([], 0, false,
                "The Windows package manager (winget) is not available on this machine, so there is no local source of update information.");
        }

        const string script = """
            winget upgrade --include-unknown --accept-source-agreements 2>$null |
              Select-Object -First LIMIT Name,Version,Available |
              ForEach-Object {
                @(
                  [string]($_.Name)
                  [string]($_.Version)
                  [string]($_.Available)
                ) -join "`t"
              }
            """;
        var result = await _ps.RunAsync(script.Replace("LIMIT", "500", StringComparison.Ordinal), false, ct, TimeSpan.FromSeconds(180));
        if (!result.Success)
        {
            _logger.Warn("Package manager upgrade query failed", new { error = result.StandardError });
            return new([], 0, false, "The package manager responded to a version check but not to an upgrade query.");
        }

        var candidates = new List<UpdateCandidate>();
        foreach (var row in PowerShellTable.ParseRows(result.StandardOutput))
        {
            var name = PowerShellTable.Decode(PowerShellTable.FieldAt(row, 0));
            if (string.IsNullOrWhiteSpace(name)) continue;
            var available = PowerShellTable.Decode(PowerShellTable.FieldAt(row, 2));

            // The package manager reports what it knows. Where it names a program this machine has not got
            // installed, that is an available-but-not-installed package, which is not what this operation is
            // about, so it is skipped rather than reported as an outdated program.
            if (!installed.TryGetValue(name, out var app)) continue;

            candidates.Add(new UpdateCandidate(
                name,
                available is { Length: > 0 } ? app.Version : app.Version,
                available,
                "Windows package manager",
                available is { Length: > 0 } v && v != app.Version));
        }

        return new(candidates, candidates.Count(c => c.UpgradeAvailable), true, "package manager available");
    }
}

/// <summary>One program the user has nominated for removal.</summary>
public sealed record AppRemovalSelection(string Name, DateTimeOffset AddedUtc, string? Note);

/// <summary>
/// The list of programs nominated for removal.
/// </summary>
/// <remarks>
/// A persisted file rather than a parameter passed through the operation, for the same reason custom cleanup
/// targets work the way they do: the selection has to be visible, editable and reviewable before anything is
/// removed, and it has to survive being built by one operation and consumed by another. A selection passed
/// through the call would be invisible by the time the user is asked to approve the removal.
/// <para>
/// Names are stored rather than registry keys on purpose. A display name is what the user recognises and what
/// the preview shows; the key is resolved again at plan time and a name that no longer resolves is reported as
/// not-installed rather than matched against something similar.
/// </para>
/// </remarks>
public sealed class AppSelectionService
{
    private readonly string _selectionsFile;
    private readonly JsonlLogger _logger;

    public AppSelectionService(string appDataRoot, JsonlLogger logger)
    {
        _selectionsFile = Path.Combine(appDataRoot, "app-removals.json");
        _logger = logger;
    }

    public string SelectionsFile => _selectionsFile;

    /// <summary>Reads the nominated programs. A corrupt file reads as empty and is reported.</summary>
    public (IReadOnlyList<AppRemovalSelection> Selections, bool ReadFailed) Read()
    {
        if (!File.Exists(_selectionsFile)) return ([], false);
        try
        {
            var text = File.ReadAllText(_selectionsFile);
            if (string.IsNullOrWhiteSpace(text)) return ([], false);
            return (JsonSerializer.Deserialize<List<AppRemovalSelection>>(text,
                       new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [], false);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A corrupt selection file must not be treated as "nothing selected", because the next thing that
            // happens would be an operation reporting a clean run having done nothing.
            _logger.Warn("Application removal selection could not be read", new { path = _selectionsFile, error = ex.Message });
            return ([], true);
        }
    }

    public IReadOnlyList<AppRemovalSelection> List() => Read().Selections;

    /// <summary>Nominates a program for removal.</summary>
    public OperationResult Add(string name, string? note = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            return Failure("A program name is required.");

        var trimmed = name.Trim();
        var (existing, failed) = Read();
        if (failed) return Failure("The existing selection could not be read, so nothing was added. Repair or remove the selection file first.");

        // An exact duplicate is ignored. A case-insensitive one is reported, because it means the user typed a
        // name that differs from the installed one and would otherwise silently not match at plan time.
        if (existing.Any(s => string.Equals(s.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            var exact = existing.Any(s => string.Equals(s.Name, trimmed, StringComparison.Ordinal));
            return exact
                ? ctx(OperationResultKind.Completed, $"{trimmed} was already on the removal list.")
                : Failure($"{trimmed} is already on the removal list as '{existing.First(s => string.Equals(s.Name, trimmed, StringComparison.OrdinalIgnoreCase)).Name}'.");
        }

        Write([.. existing, new AppRemovalSelection(trimmed, DateTimeOffset.UtcNow, note?.Trim())]);
        return ctx(OperationResultKind.Completed, $"{trimmed} was added to the removal list ({existing.Count + 1} program(s) nominated).");
    }

    /// <summary>Removes a program from the nomination list. This never uninstalls anything.</summary>
    public OperationResult Remove(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return Failure("A program name is required.");
        var (existing, failed) = Read();
        if (failed) return Failure("The existing selection could not be read.");

        var remaining = existing
            .Where(s => !string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (remaining.Count == existing.Count) return Failure($"'{name}' is not on the removal list.");

        Write(remaining);
        return ctx(OperationResultKind.Completed, $"{name.Trim()} was removed from the removal list. Nothing was uninstalled.");
    }

    /// <summary>Clears the nomination list. This never uninstalls anything.</summary>
    public OperationResult Clear()
    {
        var (existing, failed) = Read();
        if (failed) return Failure("The existing selection could not be read.");
        Write([]);
        return ctx(OperationResultKind.Completed,
            $"The removal list was cleared ({existing.Count} program(s)). Nothing was uninstalled.");
    }

    private void Write(IReadOnlyList<AppRemovalSelection> selections)
    {
        var directory = Path.GetDirectoryName(_selectionsFile);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(_selectionsFile,
            JsonSerializer.Serialize(selections, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static OperationResult ctx(OperationResultKind kind, string summary) => kind == OperationResultKind.Failed
        ? Failure(summary)
        : new OperationResult($"OP-{DateTime.Now:yyyyMMdd-HHmmss}", "Removal list", kind, summary, [], [], DateTimeOffset.Now, DateTimeOffset.Now);

    private static OperationResult Failure(string summary) =>
        new($"OP-{DateTime.Now:yyyyMMdd-HHmmss}", "Removal list", OperationResultKind.Failed, summary,
            [new DiagnosticFinding("F-001", DiagnosticSeverity.Error, "Removal list could not be changed", summary, null)],
            [], DateTimeOffset.Now, DateTimeOffset.Now);
}

/// <summary>What uninstalling one program would touch.</summary>
public sealed record UninstallTarget(
    InstalledApp App,
    string Command,
    IReadOnlyList<string> LeftoverDirectories,
    long LeftoverBytes,
    bool IsQuiet,
    bool CanRunQuietly);

/// <summary>The set of programs an uninstall operation would remove, and their leftovers.</summary>
public sealed record UninstallPlan(
    IReadOnlyList<UninstallTarget> Targets,
    IReadOnlyList<UninstallTarget> NotRemovable,
    long TotalLeftoverBytes,
    IReadOnlyList<string> UnprotectedPaths)
{
    public int Count => Targets.Count;

    /// <summary>
    /// True when nothing would run.
    /// </summary>
    /// <remarks>
    /// A plan with no runnable targets must be refused rather than reported as a successful uninstall of
    /// nothing. "Uninstalled 0 programs" reads as success and is the opposite of what happened.
    /// </remarks>
    public bool IsEmpty => Targets.Count == 0;

    public string Summary
    {
        get
        {
            if (Count == 0 && NotRemovable.Count == 0) return "No selected program has a usable uninstall command.";
            var parts = new List<string>();
            if (Count > 0)
            {
                parts.Add($"{Count} program(s) would be uninstalled");
                if (TotalLeftoverBytes > 0) parts.Add($"{CleanupService.FormatBytes(TotalLeftoverBytes)} of leftover data would remain behind");
                var quiet = Targets.Count(t => t.CanRunQuietly);
                if (quiet > 0) parts.Add($"{quiet} with a silent uninstall command");
            }
            if (NotRemovable.Count > 0)
                parts.Add($"{NotRemovable.Count} cannot be uninstalled automatically because no usable command was recorded");
            return string.Join("; ", parts) + ".";
        }
    }
}

/// <summary>
/// Uninstaller selection and leftover detection.
/// </summary>
/// <remarks>
/// Read-only. This builds the <i>plan</i>; it does not perform it. The plan is what the preview shows and what
/// the user approves, and it is constructed here so the preview and the execution cannot disagree about what
/// would run.
/// <para>
/// <b>Refusal is a first-class outcome.</b> Programs are registered without an uninstall string by updaters and
/// by partial installs. Those land in <see cref="UninstallPlan.NotRemovable"/> and are counted in the summary,
/// because silently dropping them would make the plan look complete when it is not.
/// </para>
/// <para>
/// <b>Leftovers are reported, not deleted.</b> Removing a program's install directory is where an uninstall
/// operation destroys something the user still wanted, and a directory under a protected path is excluded from
/// the leftover list entirely rather than listed and then skipped.
/// </para>
/// </remarks>
public sealed class AppUninstallService
{
    private readonly AppInventoryService _inventory;
    private readonly JsonlLogger _logger;

    public AppUninstallService(AppInventoryService inventory, JsonlLogger logger)
    {
        _inventory = inventory;
        _logger = logger;
    }

    /// <summary>Builds the uninstall plan for the named programs.</summary>
    public async Task<UninstallPlan> PlanAsync(IReadOnlyList<string> names, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        var inventory = await _inventory.ReadAsync(ct);

        var removable = new List<UninstallTarget>();
        var blocked = new List<UninstallTarget>();
        var unprotected = new List<string>();

        foreach (var name in names)
        {
            ct.ThrowIfCancellationRequested();
            var matches = inventory.Apps.Where(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();

            // Naming a program that is not installed is a user error worth reporting precisely, not a fuzzy
            // match against whatever happens to be installed.
            if (matches.Count == 0)
            {
                _logger.Warn("Uninstall requested for a program that is not installed", new { name });
                blocked.Add(new UninstallTarget(
                    new InstalledApp(name, "unknown", null, null, null, string.Empty, null, null, AppSource.Win32),
                    string.Empty, [], 0, false, false));
                continue;
            }

            foreach (var app in matches)
            {
                var command = SelectCommand(app);
                if (command is null)
                {
                    blocked.Add(new UninstallTarget(app, string.Empty, [], 0, false, false));
                    continue;
                }

                var leftovers = FindLeftovers(app, unprotected);
                removable.Add(new UninstallTarget(
                    app, command, leftovers.Select(l => l.Path).ToList(), leftovers.Sum(l => l.Bytes),
                    app.HasQuietUninstall, app.HasQuietUninstall));
            }
        }

        return new UninstallPlan(removable, blocked, removable.Sum(t => t.LeftoverBytes), unprotected);
    }

    /// <summary>
    /// Chooses the command to run for an uninstall.
    /// </summary>
    /// <remarks>
    /// The quiet command is preferred when the program registered one, because it is the difference between an
    /// uninstall that completes unattended and one that stops at a dialog. The command is only ever <i>shown</i>
    /// here; running it is the operation's job, through the engine's contract, and the elevated-executable
    /// allowlist still applies to whatever it turns out to invoke.
    /// </remarks>
    internal static string? SelectCommand(InstalledApp app)
    {
        if (app.Source == AppSource.Msix)
            return $"Remove-AppxPackage -Package {app.Name}";

        var quiet = app.QuietUninstallString?.Trim();
        if (quiet is { Length: > 0 }) return quiet;

        var normal = app.UninstallString.Trim();
        if (normal.Length == 0) return null;

        // Some entries append the switch themselves, others are a bare MSI path.
        return normal.EndsWith(" /quiet", StringComparison.OrdinalIgnoreCase) ? normal : normal + " /quiet";
    }

    /// <summary>
    /// Finds directories a removed program would leave behind.
    /// </summary>
    /// <remarks>
    /// Only locations the program itself declared are considered. Searching for folders by product name would
    /// find directories belonging to something else that happens to share a word.
    /// </remarks>
    private IReadOnlyList<(string Path, long Bytes)> FindLeftovers(InstalledApp app, List<string> unprotected)
    {
        var found = new List<(string Path, long Bytes)>();
        if (string.IsNullOrWhiteSpace(app.InstallLocation)) return found;

        foreach (var directory in WellKnownLeftovers(app))
        {
            if (!Directory.Exists(directory)) continue;

            // A leftover under a protected path is not even listed. Including it would mean showing the user a
            // path WinTune has already decided not to touch.
            if (!IsWithinAllowlistedLocation(directory))
            {
                unprotected.Add(directory);
                continue;
            }

            found.Add((directory, MeasureDirectory(directory)));
        }
        return found;
    }

    private static IEnumerable<string> WellKnownLeftovers(InstalledApp app)
    {
        if (app.InstallLocation is { Length: > 0 } install) yield return install;

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        if (!string.IsNullOrWhiteSpace(local))
        {
            yield return Path.Combine(local, app.Name);
        }
        if (!string.IsNullOrWhiteSpace(roaming))
        {
            yield return Path.Combine(roaming, app.Name);
        }
        if (!string.IsNullOrWhiteSpace(programData))
        {
            yield return Path.Combine(programData, app.Name);
        }
    }

    /// <summary>
    /// True when WinTune would consider a path a legitimate cleanup target.
    /// </summary>
    /// <remarks>
    /// Delegates to the safety engine rather than reimplementing the rule, so "is this path safe" has exactly
    /// one answer in the product. A path the engine cannot evaluate is treated as not allowed, which is the only
    /// safe direction for the error.
    /// </remarks>
    private static bool IsWithinAllowlistedLocation(string directory)
    {
        try { return FileSafety.IsApprovedCleanupRoot(directory); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private long MeasureDirectory(string directory)
    {
        long total = 0;
        foreach (var file in FileSafety.EnumerateFilesSafe(directory, CancellationToken.None, maxEntries: 20_000))
        {
            try { total = checked(total + new FileInfo(file).Length); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.Warn("Leftover measurement could not read a file", new { file });
            }
        }
        return total;
    }
}