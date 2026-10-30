using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using WinTune.Infrastructure;

namespace WinTune.Theming;

public enum AppTheme
{
    System = 0,
    Dark = 1,
    Light = 2
}

public enum ThemeVariant
{
    Dark = 0,
    Light = 1,
    HighContrast = 2
}

/// <summary>The one preference the interface currently stores.</summary>
public sealed record UiPreferences
{
    public AppTheme Theme { get; init; } = AppTheme.System;
}

/// <summary>
/// Applies a palette dictionary and keeps the user's choice in the local data root.
/// </summary>
/// <remarks>
/// The three dictionaries define the same keys, so every control style uses <c>DynamicResource</c> and a swap is
/// a single dictionary replacement. High contrast is resolved from the operating system rather than offered as a
/// fourth brand theme: when the user has chosen a contrast scheme, that scheme wins.
/// </remarks>
public static class ThemeManager
{
    private const string PreferencesKind = "ui-preferences";
    private const string ThemeFolder = "Resources/Themes/";

    private static string _preferencesFile = string.Empty;
    private static bool _initialized;

    public static AppTheme Current { get; private set; } = AppTheme.System;
    public static ThemeVariant CurrentVariant { get; private set; } = ThemeVariant.Dark;

    /// <summary>Loads the saved choice and applies it. Called once before the window is created.</summary>
    public static void Initialize(string appDataRoot)
    {
        if (_initialized) return;
        _initialized = true;

        _preferencesFile = Path.Combine(appDataRoot, "ui-preferences.json");
        Current = Load();
        Apply(Current, persist: false);

        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        try { SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged; }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            // No interactive desktop (for example a service context): the saved theme still applies.
        }
    }

    public static void Apply(AppTheme theme, bool persist = true)
    {
        Current = theme;
        CurrentVariant = Resolve(theme);

        if (persist) Persist(theme);

        var app = Application.Current;
        if (app is null) return;

        var replacement = new ResourceDictionary
        {
            Source = new Uri($"{ThemeFolder}{CurrentVariant}.xaml", UriKind.Relative)
        };

        var dictionaries = app.Resources.MergedDictionaries;
        var existing = dictionaries.FirstOrDefault(d =>
            d.Source is not null && d.Source.OriginalString.Contains(ThemeFolder, StringComparison.OrdinalIgnoreCase));

        if (existing is null) dictionaries.Insert(0, replacement);
        else dictionaries[dictionaries.IndexOf(existing)] = replacement;
    }

    public static ThemeVariant Resolve(AppTheme theme)
    {
        if (SystemParameters.HighContrast) return ThemeVariant.HighContrast;

        return theme switch
        {
            AppTheme.Light => ThemeVariant.Light,
            AppTheme.Dark => ThemeVariant.Dark,
            _ => IsSystemLightTheme() ? ThemeVariant.Light : ThemeVariant.Dark
        };
    }

    public static AppTheme Next(AppTheme current) => current switch
    {
        AppTheme.System => AppTheme.Dark,
        AppTheme.Dark => AppTheme.Light,
        _ => AppTheme.System
    };

    public static string Describe(AppTheme theme) => theme switch
    {
        AppTheme.Light => "LIGHT",
        AppTheme.Dark => "DARK",
        _ => "SYSTEM"
    };

    public static string Describe(ThemeVariant variant) => variant switch
    {
        ThemeVariant.Light => "Light",
        ThemeVariant.HighContrast => "High contrast",
        _ => "Dark"
    };

    private static AppTheme Load()
    {
        if (string.IsNullOrEmpty(_preferencesFile)) return AppTheme.System;

        var read = JsonStore.Read<UiPreferences>(_preferencesFile, PreferencesKind);
        return read.Status == StoreStatus.Ok ? read.Value!.Theme : AppTheme.System;
    }

    private static void Persist(AppTheme theme)
    {
        if (string.IsNullOrEmpty(_preferencesFile)) return;

        try
        {
            JsonStore.Write(_preferencesFile, new UiPreferences { Theme = theme }, PreferencesKind);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("WinTune could not save the theme preference: {0}", ex.Message);
        }
    }

    private static void OnSystemParametersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) ReapplyOnUiThread();
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General && Current == AppTheme.System) ReapplyOnUiThread();
    }

    /// <summary>
    /// System events can arrive on a non-UI thread; the merged dictionary belongs to the dispatcher.
    /// </summary>
    private static void ReapplyOnUiThread()
    {
        var app = Application.Current;
        if (app is null) return;

        if (app.Dispatcher.CheckAccess()) Apply(Current, persist: false);
        else app.Dispatcher.BeginInvoke(() => Apply(Current, persist: false));
    }

    private static bool IsSystemLightTheme()
    {
        if (!OperatingSystem.IsWindows()) return false;

        try
        {
            var value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", null);
            return value is int enabled && enabled == 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Trace.TraceWarning("WinTune could not read the Windows theme preference: {0}", ex.Message);
            return false;
        }
    }
}
