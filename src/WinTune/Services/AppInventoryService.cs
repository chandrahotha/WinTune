using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>Where an installed program came from.</summary>
public enum AppSource
{
    /// <summary>Registered through the classic installer interface.</summary>
    Win32 = 0,

    /// <summary>Installed as an MSIX / Microsoft Store package.</summary>
    Msix = 1,

    /// <summary>A portable executable not registered with Windows at all.</summary>
    Portable = 2
}

/// <summary>One installed program.</summary>
public sealed record InstalledApp(
    string Name,
    string Version,
    string? Publisher,
    DateTimeOffset? InstallDate,
    long? SizeBytes,
    string UninstallString,
    string? QuietUninstallString,
    string? InstallLocation,
    AppSource Source)
{
    /// <summary>
    /// The registry key this app is registered under, when it has one.
    /// </summary>
    /// <remarks>
    /// Kept because an uninstall has to address the same key the app registered itself under. Deriving it back
    /// from the display name would be a guess, and uninstalling the wrong key is not recoverable.
    /// </remarks>
    public string? RegistryKey { get; init; }

    /// <summary>
    /// Whether the registration belongs to the machine or the current user.
    /// </summary>
    /// <remarks>
    /// The uninstall policy uses this to decide whether a validated MSI may be elevated. A per-user registration
    /// is untrusted input even when the command itself looks like an MSI, and a machine-wide vendor executable is
    /// still run with the user's current rights on purpose.
    /// </remarks>
    public AppInstallScope InstallScope { get; init; } = AppInstallScope.Unknown;

    /// <summary>True when an uninstall command exists. Some entries are registered without one.</summary>
    public bool CanUninstall => UninstallString.Length > 0;

    /// <summary>
    /// True when a quiet uninstall command exists.
    /// </summary>
    /// <remarks>
    /// Windows exposes a separate quiet command for installers that support it, and it is the difference
    /// between a silent uninstall and one that stops to ask questions. Its absence is not a fault; many
    /// installers simply do not offer one.
    /// </remarks>
    public bool HasQuietUninstall => !string.IsNullOrWhiteSpace(QuietUninstallString);

    public string SourceLabel => Source switch
    {
        AppSource.Msix => "Microsoft Store / MSIX",
        AppSource.Portable => "Portable (unregistered)",
        _ => "Traditional installer"
    };

    public string SizeLabel => SizeBytes is { } b && b > 0 ? CleanupService.FormatBytes(b) : "unknown";

    public string InstalledLabel => InstallDate?.ToString("yyyy-MM-dd") ?? "unknown";
}

/// <summary>The installed program inventory.</summary>
public sealed record AppInventory(
    IReadOnlyList<InstalledApp> Apps,
    int Win32Count,
    int MsixCount,
    int PortableCount,
    bool Truncated,
    IReadOnlyList<string> UnreadableKeys)
{
    public int Total => Apps.Count;

    public long? TotalKnownSizeBytes => Apps.Where(a => a.SizeBytes is > 0).Sum(a => a.SizeBytes);

    public string Summary
    {
        get
        {
            if (Apps.Count == 0) return "No installed programs were returned.";
            var parts = new List<string>
            {
                $"{Total} program(s): {Win32Count} traditional installer, {MsixCount} Store/MSIX{(PortableCount > 0 ? $", {PortableCount} portable" : "")}"
            };
            if (TotalKnownSizeBytes is { } bytes && bytes > 0) parts.Add($"{CleanupService.FormatBytes(bytes)} of known size");
            if (UnreadableKeys.Count > 0) parts.Add($"{UnreadableKeys.Count} registry key(s) could not be read");
            if (Truncated) parts.Add("the inventory hit its entry limit");
            return string.Join("; ", parts) + ".";
        }
    }
}

/// <summary>
/// Installed program inventory across all three installation models.
/// </summary>
/// <remarks>
/// Read-only. Windows has three unrelated places a program can be registered, and a tool that reads only one of
/// them looks competent and is wrong. All three are read and the source is reported per entry, because
/// "uninstall" means something completely different for an MSI than for an MSIX package.
/// <para>
/// <b>Size is unknown more often than not.</b> The uninstall registry does not record a size, so
/// <see cref="InstalledApp.SizeLabel"/> says "unknown" rather than zero — and the summary totals only the sizes
/// that were actually known, rather than treating the unknown ones as contributing nothing.
/// </para>
/// <para>
/// Nothing here uninstalls anything. <c>UninstallAsync</c> is a separate, previewed, Pro-gated operation.
/// </para>
/// </remarks>
public sealed class AppInventoryService
{
    internal const int MaxApps = 2000;

    private readonly PowerShellRunner _ps;
    private readonly JsonlLogger _logger;

    public AppInventoryService(PowerShellRunner ps, JsonlLogger logger)
    {
        _ps = ps;
        _logger = logger;
    }

    /// <summary>Lists every installed program from every registration source.</summary>
    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var inventory = await ReadAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, inventory.Summary);

        foreach (var app in inventory.Apps.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Take(40))
            ctx.Log(DiagnosticSeverity.Info, $"{app.Name} {app.Version} - {app.Publisher ?? "unknown publisher"} ({app.SourceLabel}, installed {app.InstalledLabel}, {app.SizeLabel})");

        if (inventory.Apps.Count > 40)
            ctx.Log(DiagnosticSeverity.Info, $"{inventory.Apps.Count - 40} further program(s) are in the attached report.");

        foreach (var app in inventory.Apps.Where(a => !a.CanUninstall))
        {
            ctx.Find(DiagnosticSeverity.Info, $"No uninstall command recorded: {app.Name}",
                "This program is registered with Windows but has no uninstall string, so WinTune cannot uninstall it and will not guess at a removal.",
                "Check the program's own documentation for its removal instructions. Some entries are left behind by updaters or partial installs.");
        }

        if (inventory.UnreadableKeys.Count > 0)
        {
            ctx.Find(DiagnosticSeverity.Info, $"{inventory.UnreadableKeys.Count} registry key(s) could not be read",
                "Some uninstall entries were not readable. The inventory is incomplete rather than empty, and WinTune does not pad the gap with guesses.",
                "These are normally keys owned by installers that restrict access. A machine-wide inventory will show them once WinTune is run elevated.");
        }

        return ctx.Complete(OperationResultKind.Information, inventory.Summary);
    }

    /// <summary>Reads the inventory.</summary>
    public async Task<AppInventory> ReadAsync(CancellationToken ct = default)
    {
        var (win32, unreadable) = await ReadWin32AppsAsync(ct);
        var msix = await ReadMsixAppsAsync(ct);
        var portable = await ReadPortableAppsAsync(ct, win32.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));

        var all = win32.Concat(msix).Concat(portable).ToList();
        return new AppInventory(
            all,
            win32.Count, msix.Count, portable.Count,
            all.Count >= MaxApps,
            unreadable);
    }

    private async Task<(IReadOnlyList<InstalledApp> Apps, IReadOnlyList<string> Unreadable)> ReadWin32AppsAsync(CancellationToken ct)
    {
        // Registry rather than Win32_Product. Win32_Product is a trap: instantiating it triggers a repair
        // consistency check on every MSI it finds, which can change the machine's configuration during a
        // supposedly read-only inventory.
        var roots = new (Microsoft.Win32.RegistryHive Hive, string Path, AppInstallScope Scope)[]
        {
            (Microsoft.Win32.RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", AppInstallScope.Machine),
            (Microsoft.Win32.RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", AppInstallScope.Machine),
            (Microsoft.Win32.RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", AppInstallScope.CurrentUser)
        };

        var apps = new List<InstalledApp>();
        var unreadable = new List<string>();

        foreach (var (hive, path, scope) in roots)
        {
            try
            {
                using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, Microsoft.Win32.RegistryView.Registry64);
                using var key = baseKey.OpenSubKey(path);
                if (key is null) continue;

                foreach (var name in key.GetSubKeyNames())
                {
                    ct.ThrowIfCancellationRequested();
                    if (apps.Count >= MaxApps) break;
                    try
                    {
                        using var sub = key.OpenSubKey(name);
                        if (sub is null) continue;
                        if (!ShouldInclude(sub, out var displayName)) continue;
                        apps.Add(ReadApp(sub, displayName, name, path, scope));
                    }
                    catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                    {
                        // One unreadable key must not abandon the rest of the inventory.
                        unreadable.Add($"{hive}\\{path}\\{name}");
                    }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                _logger.Warn("Uninstall registry root unreadable", new { hive, path });
                unreadable.Add($"{hive}\\{path}");
            }
        }

        return (apps, unreadable);
    }

    /// <summary>
    /// Decides whether an uninstall entry is a real program.
    /// </summary>
    /// <remarks>
    /// The registry holds far more than installed programs: component descriptors, patch entries, and entries
    /// belonging to other Microsoft products. Requiring a display name and a system-component flag filters the
    /// obvious noise, and anything still suspicious is left in rather than dropped — an inventory that silently
    /// omits a program is worse than one that lists something odd.
    /// </remarks>
    internal static bool ShouldInclude(Microsoft.Win32.RegistryKey key, out string displayName)
    {
        displayName = (key.GetValue("DisplayName") as string ?? "").Trim();
        if (displayName.Length == 0) return false;

        if (key.GetValue("SystemComponent") is int systemComponent && systemComponent == 1) return false;
        if (key.GetValue("ParentKeyName") is string parent && parent.Length > 0) return false;   // An update, not a program.

        return true;
    }

    private static InstalledApp ReadApp(
        Microsoft.Win32.RegistryKey key,
        string displayName,
        string subKeyName,
        string path,
        AppInstallScope scope)
    {
        var uninstall = (key.GetValue("UninstallString") as string ?? "").Trim();
        return new InstalledApp(
            displayName,
            (key.GetValue("DisplayVersion") as string ?? "unknown").Trim(),
            key.GetValue("Publisher") as string,
            ReadInstallDate(key),
            ReadEstimatedSize(key),
            uninstall,
            key.GetValue("QuietUninstallString") as string,
            key.GetValue("InstallLocation") as string,
            AppSource.Win32)
        {
            RegistryKey = subKeyName,
            InstallScope = scope
        };
    }

    /// <summary>
    /// Reads the install date from the registry.
    /// </summary>
    /// <remarks>
    /// Three incompatible formats exist in the wild and the registry does not record which is in use:
    /// <list type="bullet">
    /// <item><c>YYYYMMDD</c> as text — what most current installers write, e.g. "20260815".</item>
    /// <item>Unix seconds as text.</item>
    /// <item>A binary DWORD holding Unix seconds, which older Windows Installer entries use.</item>
    /// </list>
    /// Reading the common form as Unix seconds turns every date into 1970, because "20260815" parsed as a Unix
    /// count is twenty million seconds after the epoch — a plausible-looking date that is three orders of
    /// magnitude wrong. The eight-digit form is therefore tried first, and only a value that is not a valid
    /// calendar date falls through to the Unix reading. Anything still unrecognised reports no date rather than
    /// a guess.
    /// </remarks>
    internal static DateTimeOffset? ReadInstallDate(Microsoft.Win32.RegistryKey key)
    {
        switch (key.GetValue("InstallDate"))
        {
            case string text:
                return ParseCompactDate(text) ?? (long.TryParse(text, out var seconds) ? FromUnix(seconds) : null);
            case byte[] { Length: >= 4 } bytes:
                return FromUnix(BitConverter.ToInt32(bytes, 0));
            default:
                return null;
        }
    }

    /// <summary>Parses the eight-digit <c>YYYYMMDD</c> form, or null if it is not a real calendar date.</summary>
    internal static DateTimeOffset? ParseCompactDate(string? text)
    {
        if (text is not { Length: 8 }) return null;
        if (!int.TryParse(text.AsSpan(0, 4), out var year)) return null;
        if (!int.TryParse(text.AsSpan(4, 2), out var month)) return null;
        if (!int.TryParse(text.AsSpan(6, 2), out var day)) return null;
        if (year is < 1990 or > 2100 || month is < 1 or > 12 || day is < 1 or > 31) return null;
        if (!DateTime.TryParseExact($"{year:D4}-{month:D2}-{day:D2}", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var parsed)) return null;
        return new DateTimeOffset(parsed);
    }

    private static DateTimeOffset? FromUnix(long seconds) => seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    /// <summary>
    /// Reads the estimated size, which the registry records in kibibytes.
    /// </summary>
    /// <remarks>
    /// The unit is often mistaken for bytes, which turns a 2 GB program into a 2 MB one. The registry value is
    /// documented in kibibytes and is converted here.
    /// </remarks>
    internal static long? ReadEstimatedSize(Microsoft.Win32.RegistryKey key)
    {
        if (key.GetValue("EstimatedSize") is not int kibibytes || kibibytes <= 0) return null;
        return (long)kibibytes * 1024;
    }

    private async Task<IReadOnlyList<InstalledApp>> ReadMsixAppsAsync(CancellationToken ct)
    {
        const string script = """
            Get-AppxPackage |
              Select-Object -First LIMIT Name,Version,Publisher,InstallLocation |
              ForEach-Object {
                @(
                  [string]($_.Name)
                  [string]($_.Version)
                  [string]($_.Publisher)
                  [string]($_.InstallLocation)
                ) -join "`t"
              }
            """;
        var result = await _ps.RunAsync(script.Replace("LIMIT", MaxApps.ToString(), StringComparison.Ordinal), false, ct, TimeSpan.FromSeconds(90));
        if (!result.Success)
        {
            _logger.Warn("MSIX package query failed", new { error = result.StandardError });
            return [];
        }

        var apps = new List<InstalledApp>();
        foreach (var row in PowerShellTable.ParseRows(result.StandardOutput))
        {
            var name = PowerShellTable.Decode(PowerShellTable.FieldAt(row, 0));
            if (string.IsNullOrWhiteSpace(name)) continue;
            var location = PowerShellTable.Decode(PowerShellTable.FieldAt(row, 3));
            apps.Add(new InstalledApp(
                name,
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 1)) ?? "unknown",
                PowerShellTable.Decode(PowerShellTable.FieldAt(row, 2)),
                null,
                null,
                // The removal command is constructed rather than read: an MSIX package is removed by its package
                // name, and the appx cmdlet is the only supported path. It is still surfaced in the contract as
                // the uninstall string so the preview can show what would run.
                $"Remove-AppxPackage -Package '{name}'",
                null,
                location,
                AppSource.Msix)
            {
                InstallScope = AppInstallScope.CurrentUser
            });
        }
        return apps;
    }

    /// <summary>
    /// Finds unregistered portable programs in the user's usual places.
    /// </summary>
    /// <remarks>
    /// The only entry that is not discovered from a registration record, because a portable program has none.
    /// Scanned directories are the ones a user actually puts portable software in, and each executable found is
    /// checked against the registered names first so a portable copy of an installed program is not double
    /// counted as a second thing to uninstall.
    /// </remarks>
    private async Task<IReadOnlyList<InstalledApp>> ReadPortableAppsAsync(CancellationToken ct, HashSet<string> registered)
    {
        var roots = new List<string>();
        foreach (var folder in new[]
                 {
                     Environment.SpecialFolder.DesktopDirectory,
                     Environment.SpecialFolder.UserProfile,
                     Environment.SpecialFolder.Personal,
                     Environment.SpecialFolder.MyPictures
                 })
        {
            try
            {
                var path = Environment.GetFolderPath(folder);
                if (!string.IsNullOrWhiteSpace(path)) roots.Add(path);
            }
            catch (PlatformNotSupportedException)
            {
                // A folder this Windows edition does not have.
            }
        }
        roots = roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var found = new List<InstalledApp>();
        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(root, "*.exe", SearchOption.TopDirectoryOnly))
                {
                    if (found.Count >= 200) break;
                    var info = new FileInfo(file);
                    if (!LooksPortable(info)) continue;

                    var stem = Path.GetFileNameWithoutExtension(file);
                    if (registered.Contains(stem)) continue;
                    found.Add(new InstalledApp(
                        stem, info.LastWriteTimeUtc.Year.ToString(), null, null, info.Length,
                        file, null, file, AppSource.Portable)
                    {
                        InstallScope = AppInstallScope.CurrentUser
                    });
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.Warn("Portable scan could not read a folder", new { root });
            }
        }
        return found;
    }

    /// <summary>
    /// Heuristic for "probably a portable application".
    /// </summary>
    /// <remarks>
    /// A size band plus not being a Windows component. This is a heuristic and is reported as a separate source
    /// so the user can see it was a guess. Windows installers on the desktop are rare enough, and the
    /// alternative — missing them — is worse for an inventory whose job is to be complete.
    /// </remarks>
    internal static bool LooksPortable(FileInfo info)
    {
        try
        {
            if (!info.Exists) return false;
            if (info.Length < 64 * 1024 || info.Length > 2L * 1024 * 1024 * 1024) return false;
            var name = info.Name;
            return !name.StartsWith("setup", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("unins000.exe", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("uninstall.exe", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}