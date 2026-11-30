using System.Text.RegularExpressions;

namespace WinTune.Services;

/// <summary>Where a registered program is installed for.</summary>
public enum AppInstallScope
{
    Unknown = 0,
    Machine = 1,
    CurrentUser = 2
}

/// <summary>How a validated uninstall command is launched.</summary>
public enum UninstallCommandKind
{
    Process = 0,
    PowerShell = 1
}

/// <summary>
/// One uninstall command after validation, or a stated reason it will not be run.
/// </summary>
/// <remarks>
/// The display form is what the preview shows and the executable and arguments are what actually runs, so the two
/// cannot drift. <see cref="RejectReason"/> is a first-class outcome: a command WinTune will not run is reported
/// rather than guessed at or silently dropped.
/// </remarks>
public sealed record UninstallCommandPlan(
    UninstallCommandKind Kind,
    string FileName,
    string Arguments,
    bool RequiresElevation,
    bool IsSilent,
    string Display,
    string? RejectReason)
{
    public bool CanRun => RejectReason is null && FileName.Length > 0;

    public static UninstallCommandPlan Rejected(string display, string reason) =>
        new(UninstallCommandKind.Process, string.Empty, string.Empty, false, false, display, reason);
}

/// <summary>
/// Turns a registry uninstall string into a command WinTune is willing to run.
/// </summary>
/// <remarks>
/// <para>
/// The uninstall registry is writable by any process running as the user, so its values are untrusted input, not
/// instructions. The previous implementation handed the string to an elevated PowerShell process, which reduced
/// every other safety boundary to a formality: the elevated-executable allowlist only named
/// <c>powershell.exe</c>, and the command inside was whatever the registry said.
/// </para>
/// <para>
/// This policy keeps elevation to one narrow shape — a machine-wide MSI addressed by its product code — and runs
/// every vendor executable with the user's current rights. A vendor uninstaller that demands elevation fails
/// with a stated next action instead of silently becoming arbitrary elevated code execution.
/// </para>
/// <para>
/// Parsing is deliberately conservative. An ambiguous command is refused with a reason; "could not tell where
/// the executable ends" must never resolve to "run something close enough".
/// </para>
/// </remarks>
public static class UninstallCommandPolicy
{
    private static readonly Regex ProductCode = new(
        @"^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DriveAbsolutePath = new(
        @"^[A-Za-z]:[\\/]", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex MsixPackageName = new(
        @"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly char[] ShellMetacharacters = ['&', '|', '<', '>', '^', '!', '`', '%', '\r', '\n'];

    private static readonly string[] ForbiddenExecutables =
    [
        "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe",
        "mshta.exe", "rundll32.exe", "regsvr32.exe", "wsl.exe", "bash.exe"
    ];

    /// <summary>Returns a runnable command, or the most precise refusal available.</summary>
    public static UninstallCommandPlan PlanFor(InstalledApp app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (app.Source == AppSource.Msix) return Msix(app);

        UninstallCommandPlan? last = null;
        foreach (var (command, silent) in Candidates(app))
        {
            var plan = ParseWin32(app, command, silent);
            if (plan.CanRun) return plan;
            last = plan;
        }

        return last ?? UninstallCommandPlan.Rejected(
            string.Empty,
            "No uninstall command is recorded, so WinTune will not guess at a removal method.");
    }

    private static IEnumerable<(string Command, bool Silent)> Candidates(InstalledApp app)
    {
        var quiet = app.QuietUninstallString?.Trim();
        if (quiet is { Length: > 0 }) yield return (quiet, true);

        var normal = app.UninstallString.Trim();
        if (normal.Length > 0 && !string.Equals(normal, quiet, StringComparison.OrdinalIgnoreCase))
            yield return (normal, false);
    }

    private static UninstallCommandPlan ParseWin32(InstalledApp app, string raw, bool silent)
    {
        var command = raw.Trim();
        if (command.Length == 0)
            return UninstallCommandPlan.Rejected(command, "The uninstall command is empty.");
        if (command.Any(c => c is '\r' or '\n'))
            return UninstallCommandPlan.Rejected(command, "The uninstall command contains a line break.");

        if (!TrySplit(command, out var executable, out var arguments))
            return UninstallCommandPlan.Rejected(command,
                "The uninstall command could not be parsed without guessing where the executable ends.");

        var fileName = WindowsFileName(executable);
        if (fileName.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
            return ParseMsi(app, command, arguments);

        if (ForbiddenExecutables.Contains(fileName, StringComparer.OrdinalIgnoreCase))
            return UninstallCommandPlan.Rejected(command,
                $"The uninstall command runs '{fileName}', an interpreter or host that WinTune will not start on a program's behalf.");

        if (!IsAbsoluteDrivePath(executable))
            return UninstallCommandPlan.Rejected(command,
                "The uninstall command does not name an absolute Windows drive path, so it could resolve to a different program than the one listed.");

        if (!fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && !fileName.EndsWith(".com", StringComparison.OrdinalIgnoreCase))
            return UninstallCommandPlan.Rejected(command, "The uninstall command does not name a Windows executable.");

        if (arguments.IndexOfAny(ShellMetacharacters) >= 0)
            return UninstallCommandPlan.Rejected(command,
                "The uninstall command contains characters a shell would reinterpret, so WinTune will not pass it through.");

        return new UninstallCommandPlan(
            UninstallCommandKind.Process,
            executable,
            arguments,
            RequiresElevation: false,
            IsSilent: silent,
            Display: command,
            RejectReason: null);
    }

    /// <summary>
    /// Accepts only msiexec invocations that identify one product code.
    /// </summary>
    /// <remarks>
    /// msiexec is not a general-purpose uninstaller launcher: the same binary installs, repairs, patches, publishes
    /// and uninstalls whatever it is pointed at, including from a URL. Restricting it to a product-code uninstall
    /// is what makes allowing it through the elevated boundary defensible.
    /// <para>
    /// The whole raw command is checked for shell metacharacters before the product code is extracted. It used to
    /// be the other way round: the product code was found and a canonical argument string built from it, which
    /// silently discarded everything else in the command — including a trailing <c>& whoami</c>. The plan that
    /// came out was safe (the canonical string is all that ever runs), but accepting a command whose tail contains
    /// characters a shell would reinterpret is guessing: the discarded tail could equally have been a meaningful
    /// uninstaller switch. This policy refuses ambiguous commands rather than laundering them, so the metacharacter
    /// rule now runs first, exactly as it does for every other uninstall command.
    /// </para>
    /// </remarks>
    private static UninstallCommandPlan ParseMsi(InstalledApp app, string raw, string arguments)
    {
        if (arguments.IndexOfAny(ShellMetacharacters) >= 0)
            return UninstallCommandPlan.Rejected(raw,
                "The msiexec command contains characters a shell would reinterpret, so WinTune will not pass it through.");

        var productCode = FindProductCode(arguments);
        if (productCode is null)
            return UninstallCommandPlan.Rejected(raw,
                "The msiexec command does not identify a product code, so WinTune will not run a generic msiexec argument string.");

        var canonical = $"/x {productCode} /qn /norestart";
        return new UninstallCommandPlan(
            UninstallCommandKind.Process,
            "msiexec.exe",
            canonical,
            RequiresElevation: app.InstallScope == AppInstallScope.Machine,
            IsSilent: true,
            Display: $"msiexec.exe {canonical}",
            RejectReason: null);
    }

    private static UninstallCommandPlan Msix(InstalledApp app)
    {
        var packageName = app.Name.Trim();
        if (!MsixPackageName.IsMatch(packageName))
            return UninstallCommandPlan.Rejected(string.Empty,
                $"'{packageName}' is not a valid MSIX package identity, so WinTune will not build a removal command from it.");

        var script = $"Remove-AppxPackage -Package '{packageName}'";
        return new UninstallCommandPlan(
            UninstallCommandKind.PowerShell,
            "powershell.exe",
            script,
            RequiresElevation: false,
            IsSilent: true,
            Display: script,
            RejectReason: null);
    }

    private static string? FindProductCode(string arguments)
    {
        var tokens = arguments.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.Length < 2 || token[0] != '/') continue;

            var verb = char.ToLowerInvariant(token[1]);
            if (verb is not ('x' or 'i')) continue;

            var inline = token[2..].Trim().Trim('"');
            if (inline.Length > 0 && ProductCode.IsMatch(inline)) return inline;

            if (inline.Length == 0 && i + 1 < tokens.Length)
            {
                var next = tokens[i + 1].Trim('"');
                if (ProductCode.IsMatch(next)) return next;
            }
        }
        return null;
    }

    /// <summary>
    /// Splits an unquoted or quoted executable from its arguments without invoking a shell parser.
    /// </summary>
    /// <remarks>
    /// An unquoted path containing spaces is ambiguous by construction. It is refused later by the ".exe/.com"
    /// requirement rather than accepted with a guessed boundary.
    /// </remarks>
    private static bool TrySplit(string command, out string executable, out string arguments)
    {
        executable = string.Empty;
        arguments = string.Empty;

        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            if (end < 1) return false;
            executable = command[1..end];
            arguments = command[(end + 1)..].Trim();
            return executable.Length > 0 && !executable.Contains('"');
        }

        var separator = command.IndexOfAny([' ', '\t']);
        if (separator < 0)
        {
            executable = command;
            return executable.Length > 0;
        }

        executable = command[..separator];
        arguments = command[separator..].Trim();
        return executable.Length > 0;
    }

    private static string WindowsFileName(string path)
    {
        var normalized = path.Replace('/', '\\');
        var separator = normalized.LastIndexOf('\\');
        return separator < 0 ? normalized : normalized[(separator + 1)..];
    }

    private static bool IsAbsoluteDrivePath(string path)
    {
        if (!DriveAbsolutePath.IsMatch(path)) return false;
        return path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)
            .All(segment => segment != "..");
    }
}
