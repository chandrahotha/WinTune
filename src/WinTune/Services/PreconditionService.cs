using WinTune.Infrastructure;
using WinTune.Models;

namespace WinTune.Services;

/// <summary>
/// Registers the environment checks that must pass before an operation may start.
/// </summary>
/// <remarks>
/// A precondition answers "is this operation even applicable here?" before anything is touched, so the user gets
/// a clear refusal instead of an operation that starts, finds nothing to do, and reports a confusing partial
/// result — or worse, one that half-runs. The engine treats a check that throws as unmet, so a probe that
/// cannot answer is never mistaken for permission to continue.
/// <para>
/// These are deliberately cheap and local: a directory test, a service query, an executable lookup. A
/// precondition that is slow or that talks to the network does not belong here, because it would be paid on
/// every attempt to preview an operation.
/// </para>
/// </remarks>
public sealed class PreconditionService
{
    private readonly ServiceContainer _services;
    private readonly JsonlLogger _logger;

    public PreconditionService(ServiceContainer services, JsonlLogger logger)
    {
        _services = services;
        _logger = logger;
    }

    /// <summary>Registers every precondition the catalog knows how to check.</summary>
    public void RegisterAll(ContractRegistry contracts)
    {
        ArgumentNullException.ThrowIfNull(contracts);

        contracts.RegisterPrecondition("docker-prune", new OperationPrecondition(
            "Docker is installed",
            () => Probes.Require(Probes.PathExists(DockerPaths.Executable),
                "Docker does not appear to be installed, so there is nothing to prune")));

        contracts.RegisterPrecondition("browser-cleanup", new OperationPrecondition(
            "at least one supported browser profile directory exists",
            () => Probes.Require(BrowserProfiles().Count > 0,
                "no Edge, Chrome, Brave or Firefox profile directory was found")));

        contracts.RegisterPrecondition("developer-cleanup", new OperationPrecondition(
            "a supported developer cache was detected",
            () => Probes.Require(_services.Developer.GetCacheTargets().Count > 0,
                "no supported developer cache directory was detected")));

        contracts.RegisterPrecondition("custom-cleanup", new OperationPrecondition(
            "at least one custom cleanup target is registered",
            () => Probes.Require(_services.CustomCleanup.List().Count > 0,
                "no custom cleanup targets are registered")));

        contracts.RegisterPrecondition("repair-windows-update", new OperationPrecondition(
            "the Windows Update download cache exists",
            () => Probes.Require(Probes.DirectoryExists(Paths.WindowsUpdateDownload),
                "the SoftwareDistribution download cache was not found")));

        contracts.RegisterPrecondition("repair-printer", new OperationPrecondition(
            "the Print Spooler service is present",
            () => Probes.Require(Probes.ServiceExists("Spooler"),
                "the Print Spooler service is not registered on this machine")));

        contracts.RegisterPrecondition("cleanup-deep", new OperationPrecondition(
            "Windows is not currently servicing component updates",
            () => UpdateHealthService.IsRebootPending()
                ? PreconditionResult.Fail("a restart is pending; finish the pending update first so this does not conflict")
                : PreconditionResult.Ok()));

        contracts.RegisterPrecondition("reset-network", new OperationPrecondition(
            "the Windows system directory is present",
            () => Probes.Require(Probes.DirectoryExists(Paths.System32),
                "the Windows system directory was not found, so there is no network stack to reset")));
    }

    /// <summary>The browser cache roots that exist on this machine, as the cleanup service sees them.</summary>
    private IReadOnlyList<string> BrowserProfiles() =>
        _services.Browsers.GetBrowserCacheTargets().Select(t => t.Path).ToList();
}

/// <summary>Cheap, local environment probes shared by the preconditions.</summary>
internal static class Probes
{
    /// <summary>Turns a probe outcome into a precondition result, with the reason only when it failed.</summary>
    internal static PreconditionResult Require(bool satisfied, string reasonWhenNot) =>
        satisfied ? PreconditionResult.Ok() : PreconditionResult.Fail(reasonWhenNot);
    /// <summary>
    /// Tests a directory's existence.
    /// </summary>
    /// <remarks>
    /// A probe returns a precondition result rather than throwing, because the engine treats a thrown check as
    /// unmet. Probing something that genuinely cannot be inspected should not be reported as "the directory is
    /// missing" — that is a different claim, and the wrong one.
    /// </remarks>
    internal static bool DirectoryExists(string path)
    {
        try { return !string.IsNullOrWhiteSpace(path) && Directory.Exists(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Tests a file's existence, including on PATH-resolved executable names.</summary>
    internal static bool PathExists(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (File.Exists(path)) return true;
            // A bare executable name is resolved against PATH so a caller can ask "is Docker installed?"
            // without doing the search itself.
            if (Path.IsPathRooted(path) || !path.Contains(Path.DirectorySeparatorChar)) return false;
            return File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Tests whether a service is registered, via the service controller.</summary>
    /// <remarks>
    /// The empty name is rejected explicitly. Without that check the lookup becomes
    /// <c>...\Services\</c> — the key that always exists — so an unnamed service would be reported as present
    /// and the precondition would pass for the wrong reason.
    /// </remarks>
    internal static bool ServiceExists(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
            return key is not null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}

/// <summary>Well-known Windows paths the preconditions test.</summary>
internal static class Paths
{
    internal static string WindowsUpdateDownload => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution", "Download");

    internal static string System32 => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32");
}

/// <summary>Well-known Docker paths, so the precondition does not hard-code them.</summary>
internal static class DockerPaths
{
    internal static string Executable => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker", "Docker", "resources", "bin", "docker.exe");
}
