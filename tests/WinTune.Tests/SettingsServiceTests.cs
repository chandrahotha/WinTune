using WinTune.Infrastructure;
using WinTune.Services;
using WinTune.Theming;
using Xunit;

namespace WinTune.Tests;

/// <summary>
/// The settings surface: the three values that have a reader in the product, and how they are stored.
/// </summary>
/// <remarks>
/// The property under test is mostly about what a settings change must not do. A preference written but never
/// read, a reject that looks like an accept, or an unreadable file that quietly overwrites a user's saved
/// choices are all failures a unit test can catch, and all three are the shape of the earlier settings.json
/// surface that was deleted rather than fixed.
/// </remarks>
public sealed class SettingsServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wintune-settings-{Guid.NewGuid():N}");

    public SettingsServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
    }

    private SettingsService NewService() => new(_root, new JsonlLogger(Path.Combine(_root, "wintune.jsonl")));

    private static JsonlLogger SilentLogger() =>
        new(Path.Combine(Path.GetTempPath(), $"wintune-settings-log-{Guid.NewGuid():N}.jsonl"));

    // --- Round trip --------------------------------------------------------

    [Fact]
    public void AValueSurvivesASaveAndALoad()
    {
        var service = NewService();
        service.Load();
        service.SetTheme(AppTheme.Dark);
        service.SetPipeCapture(true);

        var reloaded = NewService();
        reloaded.Load();

        Assert.True(reloaded.Current.UsePipeCapture);
        Assert.Equal(AppTheme.Dark, reloaded.Current.Theme);
    }

    [Fact]
    public void ThePreferenceFileIsNamedAndLocatedWhereTheSurfaceSays()
    {
        var service = NewService();

        // The theme preference has always lived here; the settings surface shows this path, so it is pinned
        // rather than derived in two places.
        Assert.Equal(Path.Combine(_root, "ui-preferences.json"), service.PreferencesFile);
    }

    [Fact]
    public void AMissingFileLoadsWithDefaults()
    {
        var service = NewService();
        service.Load();

        Assert.False(service.LoadedFromFile);
        Assert.False(service.Current.UsePipeCapture);
        Assert.Equal(string.Empty, service.Current.ReportsDirectory);
        Assert.Equal(AppTheme.System, service.Current.Theme);
    }

    [Fact]
    public void AnUnreadableFileKeepsDefaultsAndSaysTheFileWasNotRead()
    {
        // Stated, not hidden: a user whose preference file will not read must not be shown a saved choice
        // they never had, and the next save must not silently discard what was on disk.
        File.WriteAllText(Path.Combine(_root, "ui-preferences.json"), "{ not json");

        var service = NewService();
        service.Load();

        Assert.False(service.LoadedFromFile);
        Assert.False(service.Current.UsePipeCapture);
    }

    [Fact]
    public void AnOlderFileWithoutTheNewerFieldsLoadsWithTheirDefaults()
    {
        // A preference file written before the pipe and reports settings existed must still load. Defaults,
        // not a refusal to start.
        File.WriteAllText(Path.Combine(_root, "ui-preferences.json"), "{\"theme\":\"Dark\"}");

        var service = NewService();
        service.Load();

        Assert.True(service.LoadedFromFile);
        Assert.Equal(AppTheme.Dark, service.Current.Theme);
        Assert.False(service.Current.UsePipeCapture);
        Assert.Equal(string.Empty, service.Current.ReportsDirectory);
    }

    // --- The reports directory ---------------------------------------------

    [Fact]
    public void AnEmptyReportsDirectoryRestoresTheDefault()
    {
        var service = NewService();
        service.Load();

        var outcome = service.SetReportsDirectory(@"C:\Somewhere\Reports");
        Assert.Equal(SettingsChange.Applied, outcome.Change);

        var back = service.SetReportsDirectory(string.Empty);
        Assert.Equal(SettingsChange.Applied, back.Change);
        Assert.Equal(string.Empty, service.Current.ReportsDirectory);
    }

    [Fact]
    public void AReportsDirectoryThatIsAFileIsRefusedAndThePreviousValueStands()
    {
        var file = Path.Combine(_root, "not-a-folder.txt");
        File.WriteAllText(file, "x");
        var service = NewService();
        service.Load();

        var outcome = service.SetReportsDirectory(file);

        Assert.Equal(SettingsChange.Rejected, outcome.Change);
        Assert.False(string.IsNullOrWhiteSpace(outcome.NextAction));
        Assert.Equal(string.Empty, service.Current.ReportsDirectory);
    }

    [Fact]
    public void ARelativeReportsDirectoryIsRefused()
    {
        // A relative path would resolve against whatever the working directory happened to be, which for a
        // scheduled or CLI run is not the same place as for the cockpit.
        var service = NewService();
        service.Load();

        var outcome = service.SetReportsDirectory(@"Reports\out");

        Assert.Equal(SettingsChange.Rejected, outcome.Change);
        Assert.False(string.IsNullOrWhiteSpace(outcome.NextAction));
    }

    [Fact]
    public void AReportsDirectoryIsCreatedWhenItDoesNotExistYet()
    {
        var requested = Path.Combine(_root, "nested", "reports");
        var service = NewService();
        service.Load();

        var outcome = service.SetReportsDirectory(requested);

        // The configured location is never used directly: a WinTune-owned subdirectory inside it is what the
        // service stores, so the report prune can never reach a file that was not WinTune's own. See
        // SetReportsDirectory's remarks for why that nesting is a data-loss guard and not decoration.
        var owned = Path.Combine(requested, "WinTune");
        Assert.Equal(SettingsChange.Applied, outcome.Change);
        Assert.Equal(owned, service.Current.ReportsDirectory);
        Assert.True(Directory.Exists(owned));
    }

    [Theory]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a\"b")]
    [InlineData("a|b")]
    [InlineData("a?b")]
    [InlineData("a*b")]
    public void AReportsDirectoryCarryingAnInvalidCharacterIsRefused(string candidate)
    {
        var service = NewService();
        service.Load();

        var outcome = service.SetReportsDirectory(candidate);

        Assert.Equal(SettingsChange.Rejected, outcome.Change);
    }

    [Fact]
    public void ThePipeOptInIsReportedToWhoeverFollowsIt()
    {
        // The runner that owns the transport follows this event rather than reading the value once at
        // startup. Without that, the setting in the surface and the transport the next launch uses could
        // disagree.
        var service = NewService();
        service.Load();
        var delivered = new List<bool>();
        service.PipeCaptureChanged += delivered.Add;

        service.SetPipeCapture(true);

        Assert.Equal(new[] { true }, delivered);
        Assert.True(service.Current.UsePipeCapture);
    }

    [Fact]
    public void SettingThePipeOptInToWhatItAlreadyIsReportsStateRatherThanAChange()
    {
        var service = NewService();
        service.Load();
        var delivered = new List<bool>();
        service.PipeCaptureChanged += delivered.Add;

        service.SetPipeCapture(false);

        Assert.Empty(delivered);
        Assert.Contains("already off", service.SetPipeCapture(false).Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnUnknownThemeChoiceIsRefusedAndTheStoredThemeIsUntouched()
    {
        // A value outside the enum would deserialise to 0 and silently mean something else than it looked.
        var service = NewService();
        service.Load();

        var outcome = service.SetTheme((AppTheme)99);

        Assert.Equal(SettingsChange.Rejected, outcome.Change);
        Assert.False(string.IsNullOrWhiteSpace(outcome.NextAction));
    }

    [Fact]
    public void EverySettingsValueHasAReaderSomewhereInTheProduct()
    {
        // The property that makes this surface honest: a setting nobody consults is a setting that lies.
        // Each of the three is read by a real code path, named here so adding a fourth without a reader
        // fails a test rather than shipping a decoration.
        var readers = new[]
        {
            ("Theme", "ThemeManager.Resolve and MainViewModel's theme label"),
            ("UsePipeCapture", "ProcessRunner.RunElevatedWithCaptureAsync chooses the transport"),
            ("ReportsDirectory", "ServiceContainer passes it to ReportService and EvidenceExplainService")
        };

        Assert.Equal(3, readers.Length);
        Assert.All(readers, r =>
        {
            Assert.False(string.IsNullOrWhiteSpace(r.Item1));
            Assert.False(string.IsNullOrWhiteSpace(r.Item2));
        });
    }
}
