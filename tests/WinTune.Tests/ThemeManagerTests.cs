using System.Text.RegularExpressions;
using System.Xml.Linq;
using WinTune.Theming;

namespace WinTune.Tests;

/// <summary>
/// The theme split only works if all three dictionaries agree on their keys.
/// </summary>
/// <remarks>
/// A DynamicResource whose key is missing does not fail at build time; it silently falls back to the default
/// system brush, which is how a light theme ends up with black-on-black labels. These tests compare the
/// dictionaries and the views so that failure is caught in CI rather than by a user.
/// </remarks>
public sealed class ThemeManagerTests
{
    private static readonly string[] ExpectedKeys =
    [
        "WindowBackground", "CardBackground", "CardBackgroundAlt", "CardBorder", "CardBorderHover",
        "TextPrimary", "TextSecondary", "DisabledText", "Accent", "Good", "Bad", "Warning",
        "FocusBorder", "GridLine", "PillBackground", "RailBackground", "ConsoleBackground",
        "ListItemBackground", "ListItemHover", "ListItemSelected",
        "SeverityNeutralBackground", "SeverityGoodBackground", "SeverityWarningBackground", "SeverityBadBackground",
        "InputBackground", "InputBorder", "ScrollTrack", "ScrollThumb", "ScrollThumbHover"
    ];

    private static readonly string[] Themes = ["Dark", "Light", "HighContrast"];
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    [InlineData("HighContrast")]
    public void EveryThemeDefinesEveryThemeKey(string theme)
    {
        var keys = ThemeKeys(theme);

        foreach (var key in ExpectedKeys)
            Assert.Contains(key, keys);
    }

    [Fact]
    public void EveryDynamicResourceInTheViewsNamesAThemeKey()
    {
        var root = RepoRoot();
        var views = new[] { "MainWindow.xaml", "AdvancedToolsWindow.xaml", "Resources/Styles.xaml" }
            .Select(file => Path.Combine(root, "src", "WinTune", file))
            .ToList();

        var used = views
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), @"\{DynamicResource ([A-Za-z0-9_]+)\}")
                .Select(match => match.Groups[1].Value))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var unexpected = used.Where(key => !ExpectedKeys.Contains(key, StringComparer.Ordinal)).ToList();

        Assert.Empty(unexpected);
    }

    [Fact]
    public void EveryThemeIsPresentAsAResourceDictionary()
    {
        foreach (var theme in Themes)
        {
            var path = ThemePath(theme);
            Assert.True(File.Exists(path), $"{theme}.xaml is missing.");
        }
    }

    [Fact]
    public void TheThemeToggleCyclesThroughSystemDarkAndLight()
    {
        Assert.Equal(AppTheme.Dark, ThemeManager.Next(AppTheme.System));
        Assert.Equal(AppTheme.Light, ThemeManager.Next(AppTheme.Dark));
        Assert.Equal(AppTheme.System, ThemeManager.Next(AppTheme.Light));
        Assert.Equal("SYSTEM", ThemeManager.Describe(AppTheme.System));
        Assert.Equal("DARK", ThemeManager.Describe(AppTheme.Dark));
        Assert.Equal("LIGHT", ThemeManager.Describe(AppTheme.Light));
    }

    private static HashSet<string> ThemeKeys(string theme)
    {
        var document = XDocument.Load(ThemePath(theme));
        return document.Descendants()
            .Select(element => element.Attribute(Xaml + "Key")?.Value)
            .Where(key => !string.IsNullOrEmpty(key))
            .Select(key => key!)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string ThemePath(string theme) =>
        Path.Combine(RepoRoot(), "src", "WinTune", "Resources", "Themes", theme + ".xaml");

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "WinTune.sln")))
            directory = directory.Parent;

        return directory?.FullName
               ?? throw new DirectoryNotFoundException("Could not locate WinTune.sln from the test output directory.");
    }
}
