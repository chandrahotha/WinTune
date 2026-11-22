using System.Diagnostics;
using WinTune.Infrastructure;
using WinTune.Theming;

namespace WinTune.Services;

/// <summary>Why a settings value could not be accepted.</summary>
public enum SettingsChange
{
    /// <summary>The value was accepted and is now in effect.</summary>
    Applied,

    /// <summary>The value was left exactly as it was, and why.</summary>
    Rejected
}

/// <summary>
/// The outcome of a settings change: what happened, and what the user should do about it.
/// </summary>
/// <remarks>
/// A settings write that fails is reported like any other failure in this product — with a state label and a
/// next action — rather than silently reverting. Silent reversion is the failure mode that leaves a user
/// certain a preference is on when it is not.
/// </remarks>
public sealed record SettingsOutcome(SettingsChange Change, string Message, string? NextAction = null)
{
    public static SettingsOutcome Applied_(string message) => new(SettingsChange.Applied, message);

    public static SettingsOutcome Rejected(string message, string? nextAction = null) =>
        new(SettingsChange.Rejected, message, nextAction);
}

/// <summary>
/// Reads and writes the user's settings, over the same preference file the theme already uses.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why one service owns this.</b> The earlier <c>settings.json</c> surface was deleted because it had writers
/// and no readers: it looked like a settings screen and changed nothing. This service is the single reader, and
/// every value it holds has a code path that consults it — the theme through <see cref="ThemeManager"/>, the
/// capture transport through <see cref="ProcessRunner"/>, and the reports directory through the report services.
/// </para>
/// <para>
/// <b>Why the file is shared with the theme.</b> A second file means two schemas, two atomic-write paths and two
/// places for "missing versus corrupt" to be answered differently. The theme preference is already stored here,
/// and adding fields to one store is a smaller change than a parallel one.
/// </para>
/// <para>
/// <b>An unreadable file keeps the last known state.</b> A corrupt preference file must not rewrite itself over
/// the user's data on the next save: the in-memory state is kept and the write either succeeds and repairs the
/// file, or fails and is reported. If the file could not be read at startup, that is stated rather than hidden.
/// </para>
/// </remarks>
public sealed class SettingsService
{
    private readonly string _preferencesFile;
    private readonly JsonlLogger _logger;
    private UiPreferences _current = new();
    private bool _loadedFromFile;

    public SettingsService(string appDataRoot, JsonlLogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appDataRoot);
        _preferencesFile = Path.Combine(appDataRoot, "ui-preferences.json");
        _logger = logger;
    }

    /// <summary>The path the preferences live at, so the settings surface can show where it writes.</summary>
    public string PreferencesFile => _preferencesFile;

    /// <summary>True when the file on disk was read successfully at startup.</summary>
    public bool LoadedFromFile => _loadedFromFile;

    /// <summary>The settings in force right now.</summary>
    public UiPreferences Current => _current;

    /// <summary>
    /// Raised when the capture-transport choice changes, so the runner that owns the transport can follow it.
    /// </summary>
    /// <remarks>
    /// An event rather than a poll: the transport is chosen per elevated launch, and a value read once at
    /// startup would make the setting in the surface disagree with what the next launch does. An elevated
    /// process already running keeps the transport it was started with — the choice applies to the next
    /// launch, which is the behaviour the settings surface states.
    /// </remarks>
    public event Action<bool>? PipeCaptureChanged;

    /// <summary>
    /// Loads the preferences from disk. A missing file is the documented default, not an error.
    /// </summary>
    public void Load()
    {
        var read = JsonStore.Read<UiPreferences>(_preferencesFile, "ui-preferences");
        if (read.HasValue && read.Value is not null)
        {
            _current = read.Value;
            _loadedFromFile = true;
            return;
        }

        _current = new UiPreferences();
        _loadedFromFile = false;

        if (read.ReadFailed)
        {
            // Recorded, not thrown. A user with an unreadable preference file still gets a working app with the
            // defaults; the state is stated in the settings surface so it is not mistaken for a saved choice.
            _logger.Warn("The preference file could not be read, so defaults are in force", new
            {
                file = _preferencesFile,
                status = read.Status.ToString(),
                detail = read.Detail
            });
        }
    }

    /// <summary>
    /// Sets the theme, applying it as well as storing it.
    /// </summary>
    public SettingsOutcome SetTheme(AppTheme theme)
    {
        if (!Enum.IsDefined(theme))
        {
            return SettingsOutcome.Rejected(
                "That theme choice is not one WinTune knows.",
                "Pick one of the themes listed in the settings surface.");
        }

        _current = _current with { Theme = theme };
        ThemeManager.Apply(theme);
        return Persist("Theme");
    }

    /// <summary>
    /// Sets whether elevated output is captured over a named pipe.
    /// </summary>
    /// <remarks>
    /// Takes effect on the next elevated launch rather than mid-operation: an elevated child already running
    /// holds the transport it was started with, and re-plumbing it underneath would mean killing work the user
    /// approved. The setting surface states that, so the delay is visible rather than surprising.
    /// </remarks>
    public SettingsOutcome SetPipeCapture(bool enabled)
    {
        if (_current.UsePipeCapture == enabled)
        {
            // Stated rather than silently rewritten: a change that did nothing is reported as the state it
            // left, so the user is not told a change happened when none did.
            return SettingsOutcome.Applied_(enabled ? "Pipe capture is already on." : "Pipe capture is already off.");
        }

        _current = _current with { UsePipeCapture = enabled };
        var persisted = Persist(enabled ? "Pipe capture on" : "Pipe capture off");
        if (persisted.Change == SettingsChange.Applied) PipeCaptureChanged?.Invoke(enabled);
        return persisted;
    }

    /// <summary>
    /// Sets the directory reports are written to. An empty path restores the default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The directory is validated before it is accepted, because a path that turns out to be wrong only after
    /// reports have been written there is a data-loss-shaped problem: reports would be missing from where the
    /// user was told to look, with no failure at the time of writing.
    /// </para>
    /// <para>
    /// <b>Reports always go into a WinTune-owned subdirectory.</b> A configured location is not used directly;
    /// a <c>WinTune</c> subdirectory is created inside it and used instead. That is not decoration: the report
    /// save prunes its directory, and a directory that starts out holding someone else's files is a directory
    /// that could lose them. Deriving a WinTune-owned folder means the prune can never reach a foreign file even
    /// by mistake, and it is stated here rather than left implicit.
    /// </para>
    /// <para>
    /// A reparse point is refused rather than followed, for the same reason every other write in this product
    /// refuses one: a junction is a way to make a path mean somewhere else than it appears to.
    /// </para>
    /// </remarks>
    public SettingsOutcome SetReportsDirectory(string? path)
    {
        var requested = path?.Trim() ?? string.Empty;

        if (requested.Length == 0)
        {
            _current = _current with { ReportsDirectory = string.Empty };
            return Persist("Reports directory reset to the default");
        }

        // Refused before any resolution: a relative or drive-relative path would resolve against WinTune's
        // working directory, which is not the same place for a scheduled or CLI run as for the cockpit. GetFullPath
        // would happily turn "Reports\out" into an absolute path somewhere else entirely, and the fully-qualified
        // check below it would then never fire, so the raw input is what is tested here.
        if (!Path.IsPathFullyQualified(requested))
        {
            return SettingsOutcome.Rejected(
                "That path is relative, and a relative path would depend on WinTune's working directory, which differs between the cockpit, a scheduled task and a command line.",
                "Type a complete path, such as D:\\Reports, or leave this empty to use the default.");
        }

        if (requested.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return SettingsOutcome.Rejected(
                "That path contains characters Windows does not allow in a file name.",
                "Choose a folder with the browse button, or type a path using letters, digits, spaces and punctuation Windows accepts.");
        }

        string full;
        try
        {
            full = Path.GetFullPath(requested);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return SettingsOutcome.Rejected(
                $"That path is not a path Windows can resolve ({ex.Message}).",
                "Pick a folder on a local drive.");
        }

        if (!Path.IsPathFullyQualified(full))
        {
            return SettingsOutcome.Rejected(
                "The reports directory needs to be a full path, such as D:\\Reports.",
                "Type a complete path, or leave this empty to use the default.");
        }

        if (File.Exists(full))
        {
            return SettingsOutcome.Rejected(
                "That path is a file, not a folder.",
                "Pick a folder. Reports are written as files inside it.");
        }

        // The WinTune-owned subdirectory inside the chosen location, so nothing outside WinTune's own folder
        // is ever a place the report prune can look.
        var owned = Path.Combine(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), "WinTune");

        try
        {
            if (Directory.Exists(full) && FileSafety.IsReparseOrOfflineOrUnknown(full))
            {
                return SettingsOutcome.Rejected(
                    "That folder is a link or an offline placeholder, so WinTune will not write reports into it.",
                    "Pick a real local folder. Following a link would write reports somewhere other than where they appear to be.");
            }

            Directory.CreateDirectory(owned);

            if (FileSafety.IsReparseOrOfflineOrUnknown(owned))
            {
                return SettingsOutcome.Rejected(
                    $"WinTune could not create its own reports folder inside that location.",
                    "Pick a folder on a local drive you can write to, or leave this empty to use the default.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SettingsOutcome.Rejected(
                $"WinTune cannot create or write that folder ({ex.Message}).",
                "Pick a folder you have permission to write to, or leave this empty to use the default.");
        }

        _current = _current with { ReportsDirectory = owned };
        return Persist("Reports directory");
    }

    /// <summary>
    /// Writes the current values, reporting whether the save actually landed.
    /// </summary>
    private SettingsOutcome Persist(string what)
    {
        try
        {
            JsonStore.Write(_preferencesFile, _current, "ui-preferences");
            // The theme is applied by the caller path when it is the value that changed; the preference file is
            // the durable record for all three.
            return SettingsOutcome.Applied_($"{what} saved.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("WinTune could not save settings: {0}", ex.Message);
            return SettingsOutcome.Rejected(
                $"WinTune could not save that setting ({ex.Message}). It stays in effect until WinTune is closed.",
                "Check that the WinTune data folder is writable, then change the setting again. If the folder is on a full disk, free some space first.");
        }
    }
}
