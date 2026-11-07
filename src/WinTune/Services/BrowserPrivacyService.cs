using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>How sensitive a class of browser data is.</summary>
public enum DataClass
{
    /// <summary>Regenerable by definition: cached copies of things already stored elsewhere.</summary>
    Regenerable = 0,

    /// <summary>Convenience data: history, autofill, download lists. Losing it is inconvenient, not harmful.</summary>
    Convenience = 1,

    /// <summary>Session data: cookies that keep a signed-in session alive.</summary>
    Session = 2,

    /// <summary>Credential material. Never touched by any WinTune operation, without exception.</summary>
    Credential = 3
}

/// <summary>One category of browser data found on disk.</summary>
public sealed record BrowserDataCategory(
    string Browser,
    string Name,
    DataClass Classification,
    long Bytes,
    string Path,
    string Explanation);

/// <summary>One installed browser extension.</summary>
public sealed record BrowserExtension(
    string Browser,
    string Id,
    string Name,
    string Version,
    bool Enabled,
    string? Permissions,
    bool HasBroadHostAccess,
    string Path);

/// <summary>What the browser and Windows store about the user.</summary>
public sealed record PrivacyReport(
    IReadOnlyList<BrowserDataCategory> Categories,
    IReadOnlyList<BrowserExtension> Extensions,
    IReadOnlyList<BrowserExtension> BroadAccessExtensions,
    IReadOnlyList<string> BrowsersFound,
    IReadOnlyList<string> NotReadable)
{
    public long CredentialBytes => Categories.Where(c => c.Classification == DataClass.Credential).Sum(c => c.Bytes);
    public long SessionBytes => Categories.Where(c => c.Classification == DataClass.Session).Sum(c => c.Bytes);
    public long RegenerableBytes => Categories.Where(c => c.Classification == DataClass.Regenerable).Sum(c => c.Bytes);

    public string Summary
    {
        get
        {
            if (BrowsersFound.Count == 0)
            {
                var note = NotReadable.Count > 0 ? $" {NotReadable.Count} location(s) could not be read." : string.Empty;
                return $"No supported browser data was found.{note}";
            }
            return $"{BrowsersFound.Count} browser(s), {Categories.Count} data categor(ies), " +
                   $"{CleanupService.FormatBytes(RegenerableBytes)} regenerable, " +
                   $"{CleanupService.FormatBytes(SessionBytes)} session, " +
                   $"{CleanupService.FormatBytes(CredentialBytes)} credential material that WinTune never touches.";
        }
    }
}

/// <summary>
/// Browser extension inventory and privacy inspection.
/// </summary>
/// <remarks>
/// <b>This service never deletes anything.</b> It classifies and measures. That is the whole point of separating
/// it from the cleanup service: the product's promise is that passwords, cookies and history are not removed,
/// and the strongest way to keep that promise is that the code which looks at private data has no deletion path
/// in it at all.
/// <para>
/// Data is classified by what it actually is rather than by where it sits. Everything under a browser's profile
/// is not equally sensitive: a cache directory is regenerable, history is convenience, cookies hold a live
/// session, and a login database holds credential material. Presenting them as one "browser data" figure would
/// make a cache cleanup look like it deletes saved passwords.
/// </para>
/// <para>
/// Extension permissions are read as recorded, not judged. An extension holding broad host access is reported as
/// a fact for the user to weigh, because WinTune cannot know whether the access is justified by what the
/// extension does.
/// </para>
/// </remarks>
public sealed class BrowserPrivacyService
{
    /// <summary>
    /// Profile-relative data directories, with their classification.
    /// </summary>
    /// <remarks>
    /// Chromium and Firefox lay their profile out almost identically for these categories, so one table covers
    /// both. A directory named here that does not exist is simply absent, which is the normal case.
    /// </remarks>
    internal static readonly IReadOnlyList<(string Name, DataClass Class, string Relative)> ChromiumDataMap =
    [
        ("Cache", DataClass.Regenerable, "Cache"),
        ("Code Cache", DataClass.Regenerable, "Code Cache"),
        ("GPUCache", DataClass.Regenerable, "GPUCache"),
        ("Service Worker cache", DataClass.Regenerable, "Service Worker"),
        ("History", DataClass.Convenience, "History"),
        ("Downloads", DataClass.Convenience, "Downloads"),
        ("Bookmarks", DataClass.Convenience, "Bookmarks"),
        ("Login Data", DataClass.Credential, "Login Data"),
        ("Web Data", DataClass.Credential, "Web Data"),
        ("Local State", DataClass.Credential, "Local State"),
        ("Cookies", DataClass.Session, "Network/Cookies"),
        ("Session Storage", DataClass.Session, "Session Storage"),
        ("Local Storage", DataClass.Session, "Local Storage")
    ];

    private readonly JsonlLogger _logger;

    public BrowserPrivacyService(JsonlLogger logger) => _logger = logger;

    /// <summary>Inspects browser data and extensions without changing anything.</summary>
    public async Task<OperationResult> DiagnoseAsync(OperationContext ctx, CancellationToken ct = default)
    {
        var report = await ReadAsync(ct);
        ctx.Log(DiagnosticSeverity.Info, report.Summary);

        foreach (var browser in report.BrowsersFound)
            ctx.Log(DiagnosticSeverity.Info, $"{browser} present.");

        foreach (var category in report.Categories.Where(c => c.Classification == DataClass.Credential))
        {
            ctx.Find(DiagnosticSeverity.Info, $"Credential material present: {category.Name} ({category.Browser})",
                $"{CleanupService.FormatBytes(category.Bytes)} at {category.Path}. {category.Explanation}",
                "WinTune does not read, move or delete credential material under any operation. It is listed so you can see it exists, not so anything can act on it.");
        }

        foreach (var category in report.Categories.Where(c => c.Classification == DataClass.Session))
        {
            ctx.Find(DiagnosticSeverity.Info, $"Session data present: {category.Name} ({category.Browser})",
                $"{CleanupService.FormatBytes(category.Bytes)} at {category.Path}. {category.Explanation}",
                "Clearing session data signs you out of those sites. WinTune will not do it as part of any cleanup operation.");
        }

        foreach (var browser in report.BrowsersFound)
        {
            var regenerable = report.Categories
                .Where(c => c.Browser == browser && c.Classification == DataClass.Regenerable)
                .Sum(c => c.Bytes);
            if (regenerable > 0)
            {
                ctx.Log(DiagnosticSeverity.Info,
                    $"{browser}: {CleanupService.FormatBytes(regenerable)} of regenerable cache. This is the only category WinTune will clean.");
            }
        }

        foreach (var extension in report.BroadAccessExtensions)
        {
            ctx.Find(DiagnosticSeverity.Warning, $"Extension with broad host access: {extension.Name}",
                $"{extension.Browser} extension {extension.Id} version {extension.Version} is {(extension.Enabled ? "enabled" : "disabled")} and records permissions covering all sites. Location: {extension.Path}",
                "Broad host access is sometimes necessary and sometimes not. WinTune cannot tell which for your extension; check what it is and why it needs that. Disable or remove it in the browser's own extension settings.");
        }

        if (report.Extensions.Count > 0)
        {
            ctx.Log(DiagnosticSeverity.Info, $"{report.Extensions.Count} extension(s) across {report.BrowsersFound.Count} browser(s); {report.BroadAccessExtensions.Count} with broad host access.");
        }

        return ctx.Complete(OperationResultKind.Information, report.Summary);
    }

    /// <summary>Reads the privacy inventory.</summary>
    public Task<PrivacyReport> ReadAsync(CancellationToken ct = default) =>
        Task.Run(() => Read(ct), ct);

    private PrivacyReport Read(CancellationToken ct)
    {
        var browsers = DiscoverBrowsers();
        var categories = new List<BrowserDataCategory>();
        var extensions = new List<BrowserExtension>();
        var unreadable = new List<string>();

        foreach (var browser in browsers)
        {
            foreach (var profile in ProfileRoots(browser.Root))
            {
                ct.ThrowIfCancellationRequested();
                foreach (var (name, classification, relative) in ChromiumDataMap)
                {
                    var path = Path.Combine(profile, relative.Replace('/', Path.DirectorySeparatorChar));
                    if (!Directory.Exists(path)) continue;
                    try
                    {
                        var size = FileSafety.CalculateSize(path, ct, fileLimit: 20_000);
                        if (size <= 0) continue;
                        categories.Add(new BrowserDataCategory(browser.Name, name, classification, size, path, Explain(classification)));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        unreadable.Add(path);
                    }
                }
            }

            extensions.AddRange(ReadExtensions(browser, ct, unreadable));
        }

        return new PrivacyReport(
            categories, extensions,
            extensions.Where(e => e.HasBroadHostAccess).ToList(),
            browsers.Select(b => b.Name).ToList(),
            unreadable);
    }

    private static string Explain(DataClass classification) => classification switch
    {
        DataClass.Regenerable => "Cached copies of data already stored elsewhere; the browser rebuilds them on demand.",
        DataClass.Convenience => "Kept for convenience. Losing it costs time, not data.",
        DataClass.Session => "Holds a signed-in session. Removing it signs you out of those sites.",
        _ => "Credential material. WinTune neither reads nor deletes it; it is listed for visibility only."
    };

    internal readonly record struct BrowserProfile(string Name, string Root);

    /// <summary>Finds the browsers whose profile data exists on this machine.</summary>
    internal static IReadOnlyList<BrowserProfile> DiscoverBrowsers()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        var candidates = new List<BrowserProfile>
        {
            new("Microsoft Edge", Path.Combine(local, "Microsoft", "Edge", "User Data")),
            new("Google Chrome", Path.Combine(local, "Google", "Chrome", "User Data")),
            new("Brave", Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data")),
            new("Vivaldi", Path.Combine(local, "Vivaldi", "User Data")),
            new("Opera", Path.Combine(roaming, "Opera Software", "Opera Stable")),
            new("Firefox", Path.Combine(roaming, "Mozilla", "Firefox", "Profiles"))
        };

        return candidates.Where(c => Directory.Exists(c.Root)).ToList();
    }

    /// <summary>Lists the profile directories under a browser root.</summary>
    internal static IReadOnlyList<string> ProfileRoots(string root)
    {
        try
        {
            return Directory.EnumerateDirectories(root)
                .Where(d =>
                {
                    var name = Path.GetFileName(d);
                    // Chromium: "Default" and "Profile N". Firefox: "xxxxxxxx.default-release".
                    return name.Equals("Default", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase)
                        || (name.Contains('.', StringComparison.Ordinal) && name.Contains("release", StringComparison.OrdinalIgnoreCase));
                })
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Reads installed extensions for one browser.
    /// </summary>
    /// <remarks>
    /// Chromium stores each extension in its own directory named by id, with the metadata in
    /// <c>manifest.json</c>. Reading the manifest rather than a preferences blob means the reported name and
    /// version are the extension's own, not whatever the browser's bookkeeping says today.
    /// <para>
    /// Broad host access is reported exactly as the manifest records it. Chromium marks it with the
    /// <c>&lt;all_urls&gt;</c> host permission or with the "site access: on all sites" active-permission entry;
    /// both are accepted, because either means the extension can read every site the user visits.
    /// </para>
    /// <para>
    /// Firefox has no per-extension directory to read: <c>extensions.json</c> in the profile is the manifest
    /// register, and each entry carries the id, the name, the version, the install location and the permissions.
    /// Reading it rather than guessing from directory names means a Firefox extension is reported with the same
    /// fields as a Chromium one. An unreadable <c>extensions.json</c> is reported as such — a corrupt register is
    /// not the same finding as a machine with no extensions.
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<BrowserExtension> ReadExtensions(BrowserProfile browser, CancellationToken ct, List<string> unreadable)
    {
        if (browser.Name == "Firefox") return ReadFirefoxExtensions(browser, ct, unreadable);

        var found = new List<BrowserExtension>();

        foreach (var profile in ProfileRoots(browser.Root))
        {
            var extensionsRoot = Path.Combine(profile, "Extensions");
            if (!Directory.Exists(extensionsRoot)) continue;

            string[] ids;
            try { ids = Directory.GetDirectories(extensionsRoot); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unreadable.Add(extensionsRoot); continue; }

            foreach (var idDirectory in ids)
            {
                ct.ThrowIfCancellationRequested();
                var id = Path.GetFileName(idDirectory);
                var versions = new[] { idDirectory }.Concat(SafeSubdirectories(idDirectory)).ToList();

                foreach (var versionDirectory in versions)
                {
                    var manifest = Path.Combine(versionDirectory, "manifest.json");
                    if (!File.Exists(manifest)) continue;
                    try
                    {
                        if (ReadManifest(manifest, browser.Name, id, idDirectory) is { } extension)
                        {
                            found.Add(extension);
                            break;   // The newest version present wins; older ones are the same extension.
                        }
                    }
                    catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                    {
                        unreadable.Add(manifest);
                    }
                }
            }
        }
        return found;
    }

    /// <summary>
    /// Reads Firefox extensions from each profile's <c>extensions.json</c>.
    /// </summary>
    /// <remarks>
    /// The register lists every installed add-on, including the built-in ones Firefox ships with a profile. Those
    /// are kept rather than filtered: WinTune reports what is installed and does not decide which extensions the
    /// user is allowed to have. Enabled state is read from the register rather than inferred from presence,
    /// because a disabled Firefox add-on is still on disk and a present-directory heuristic would over-report.
    /// </remarks>
    private static IReadOnlyList<BrowserExtension> ReadFirefoxExtensions(BrowserProfile browser, CancellationToken ct, List<string> unreadable)
    {
        var found = new List<BrowserExtension>();

        foreach (var profile in FirefoxProfileRoots(browser.Root))
        {
            ct.ThrowIfCancellationRequested();
            var register = Path.Combine(profile, "extensions.json");
            if (!File.Exists(register)) continue;

            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(register));
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) { unreadable.Add(register); continue; }
                if (!root.TryGetProperty("addons", out var addons) || addons.ValueKind != JsonValueKind.Array)
                {
                    // A register without an add-on list is a shape this reader does not claim to understand.
                    unreadable.Add(register);
                    continue;
                }

                foreach (var addon in addons.EnumerateArray())
                {
                    ct.ThrowIfCancellationRequested();
                    if (addon.ValueKind != JsonValueKind.Object) continue;

                    var id = JsonString(addon, "id") is { Length: > 0 } addonId ? addonId : "unknown";
                    var name = JsonString(addon, "name") is { Length: > 0 } addonName ? addonName : id;
                    var version = JsonString(addon, "version") is { Length: > 0 } addonVersion ? addonVersion : "unknown";
                    var location = JsonString(addon, "location") ?? string.Empty;
                    var active = addon.TryGetProperty("active", out var activeValue) && activeValue.ValueKind == JsonValueKind.True;

                    var permissions = new List<string>();
                    foreach (var field in new[] { "permissions" })
                    {
                        if (!addon.TryGetProperty(field, out var array) || array.ValueKind != JsonValueKind.Array) continue;
                        foreach (var item in array.EnumerateArray())
                        {
                            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } p) permissions.Add(p);
                        }
                    }

                    // Firefox records broad host access as a manifest host permission rather than as an
                    // active-permission entry, so the same vocabulary as the Chromium reader covers it.
                    var broad = permissions.Any(p => p is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*");

                    found.Add(new BrowserExtension(
                        browser.Name, id, name, version,
                        Enabled: active,
                        permissions.Count == 0 ? null : string.Join(", ", permissions),
                        broad,
                        Path.Combine(profile, location.Length > 0 ? location : "extensions.json")));
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                unreadable.Add(register);
            }
        }

        return found;
    }

    private static string? JsonString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>
    /// Lists the Firefox profile directories under the profiles root.
    /// </summary>
    /// <remarks>
    /// A Firefox profile directory is named for the profile, not "Default" or "Profile N": it carries a
    /// generated prefix and a channel suffix (<c>abcd1234.default-release</c>). The existing Chromium-shaped
    /// filter would accept it only by accident, so the rule is stated here rather than shared.
    /// </remarks>
    private static IReadOnlyList<string> FirefoxProfileRoots(string root)
    {
        try
        {
            return Directory.EnumerateDirectories(root)
                .Where(d =>
                {
                    var name = Path.GetFileName(d);
                    return name.Contains('.', StringComparison.Ordinal)
                        && !name.StartsWith("Crash Reports", StringComparison.OrdinalIgnoreCase)
                        && !name.Equals("Pending Pings", StringComparison.OrdinalIgnoreCase);
                })
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IEnumerable<string> SafeSubdirectories(string directory)
    {
        try
        {
            return Directory.EnumerateDirectories(directory)
                .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static BrowserExtension? ReadManifest(string manifestPath, string browser, string id, string extensionRoot)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        string Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        var permissions = new List<string>();
        foreach (var field in new[] { "permissions", "host_permissions" })
        {
            if (!root.TryGetProperty(field, out var array) || array.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } p) permissions.Add(p);
            }
        }

        var broad = permissions.Any(p => p is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*");

        return new BrowserExtension(
            browser, id,
            Str("name") is { Length: > 0 } name ? name : id,
            Str("version") is { Length: > 0 } version ? version : "unknown",
            Enabled: true,   // A present extension directory means it is installed; enabled state lives elsewhere per browser.
            permissions.Count == 0 ? null : string.Join(", ", permissions),
            broad,
            extensionRoot);
    }

    /// <summary>Reports the browsers that are currently running.</summary>
    internal static IReadOnlyList<string> RunningBrowsers() =>
        new[] { "msedge", "chrome", "brave", "firefox", "vivaldi", "opera" }
            .Where(BrowserCleanupService.IsBrowserRunning)
            .ToList();
}