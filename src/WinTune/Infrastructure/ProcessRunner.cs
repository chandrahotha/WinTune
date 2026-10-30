using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace WinTune.Infrastructure;

public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError, TimeSpan Duration)
{
    public bool Success => ExitCode == 0;
}

public interface IProcessExecutor
{
    Task<ProcessResult> RunAsync(string fileName, string arguments, bool runAsAdmin = false, CancellationToken ct = default, TimeSpan? timeout = null);
}

/// <summary>
/// A fully-resolved elevated launch. The privileged payload is carried in <see cref="Arguments"/>; there
/// is deliberately no field for a script file, because a script written by the non-elevated caller is
/// exactly the time-of-check/time-of-use hole this record exists to close.
/// </summary>
/// <param name="FileName">The absolute launcher that is raised to High integrity.</param>
/// <param name="Arguments">The launcher arguments; the payload for the privileged process lives here.</param>
/// <param name="CapturePath">Absolute path the elevated process writes its combined output to.</param>
internal sealed record ElevatedLaunchPlan(string FileName, string Arguments, string CapturePath);

public sealed class ProcessRunner : IProcessExecutor
{
    /// <summary>
    /// Windows tools WinTune is allowed to start with administrator rights. This allowlist is what makes
    /// elevation safe by construction: regardless of any other mistake, the process raised to High
    /// integrity can only ever be one of these known Windows binaries, so an elevation request can never
    /// be turned into arbitrary code execution. Add an entry only alongside a call site that needs it.
    /// </summary>
    internal static readonly string[] ElevatedExecutables =
        ["powershell.exe", "DISM.exe", "sfc.exe", "net.exe", "netsh.exe", "ipconfig.exe", "defrag.exe", "msiexec.exe"];

    /// <summary>
    /// The only msiexec argument shape allowed through the elevated boundary.
    /// </summary>
    /// <remarks>
    /// msiexec installs, repairs, patches and publishes as well as uninstalls, and it accepts a package from a
    /// URL. Allowlisting the binary without constraining its arguments would therefore reintroduce arbitrary
    /// elevated execution. The uninstall policy emits exactly this shape for a validated product code.
    /// </remarks>
    private static readonly Regex ElevatedMsiexecArguments = new(
        @"^/x \{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\} /qn /norestart$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Characters cmd.exe would reinterpret if they reached the inner command line. Elevated arguments are
    /// refused instead of escaped: every real WinTune argument is a constant, a service name or a drive
    /// letter, so a match here means a caller is doing something that has not been reviewed.
    /// </summary>
    private static readonly char[] ShellMetacharacters = ['&', '|', '<', '>', '^', '%', '(', ')', '"', '!'];

    /// <summary>
    /// cmd.exe silently truncates a command line at 8191 characters. Refusing a payload that approaches
    /// the limit stops a long script from being cut short and half-executed with administrator rights.
    /// </summary>
    internal const int MaxElevatedCommandLineLength = 7000;

    private readonly JsonlLogger _logger;
    public ProcessRunner(JsonlLogger logger) => _logger = logger;

    public async Task<ProcessResult> RunAsync(string fileName, string arguments, bool runAsAdmin = false, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        var started = DateTimeOffset.UtcNow;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout ?? TimeSpan.FromMinutes(5));
        _logger.Info("Process start", new { fileName, arguments, runAsAdmin });

        try
        {
            if (runAsAdmin)
                return await RunElevatedWithCaptureAsync(fileName, arguments, started, linked.Token);

            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            if (!string.IsNullOrWhiteSpace(arguments)) psi.Arguments = arguments;
            using var process = new Process { StartInfo = psi };
            try
            {
                if (!process.Start()) throw new InvalidOperationException($"Could not start {fileName}.");
                var stdoutTask = process.StandardOutput.ReadToEndAsync(linked.Token);
                var stderrTask = process.StandardError.ReadToEndAsync(linked.Token);
                await process.WaitForExitAsync(linked.Token);
                var result = new ProcessResult(process.ExitCode, await stdoutTask, await stderrTask, DateTimeOffset.UtcNow - started);
                _logger.Info("Process complete", new { fileName, result.ExitCode, result.Duration });
                return result;
            }
            catch
            {
                TryKill(process, fileName);
                throw;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.Warn("Process timed out", new { fileName, arguments });
            throw new TimeoutException($"{fileName} timed out.");
        }
        catch (Win32Exception ex) when (runAsAdmin && ex.NativeErrorCode == 1223)
        {
            _logger.Warn("Administrator approval was cancelled", new { fileName, arguments });
            throw new OperationCanceledException("Administrator approval was cancelled.", ex, ct);
        }
        catch (Exception ex)
        {
            _logger.Error("Process execution failed", ex, new { fileName, arguments, runAsAdmin });
            throw;
        }
    }

    /// <summary>
    /// Builds the elevated launch for one command.
    /// </summary>
    /// <remarks>
    /// The previous implementation wrote the command into a <c>.cmd</c> file under <c>%TEMP%</c> and then
    /// asked Windows to run that file elevated. Because the file was created by a non-elevated process in a
    /// location that process could still write to, anything able to replace the file between the write and
    /// the elevation was executed with administrator rights. The payload now travels as an argument to an
    /// allowlisted Windows binary, so there is no file whose contents can be swapped. This method is kept
    /// separate from the launch itself so the properties above can be asserted by tests.
    /// </remarks>
    internal static ElevatedLaunchPlan BuildElevationPlan(string fileName, string arguments, string captureDirectory, string captureFileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("An elevated command needs an executable name.", nameof(fileName));
        if (!Path.IsPathFullyQualified(captureDirectory))
            throw new ArgumentException("The elevated capture directory must be an absolute path.", nameof(captureDirectory));
        if (captureFileName.Length == 0
            || captureFileName.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || captureFileName.Contains(Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("The elevated capture file name must be a plain file name without a path.", nameof(captureFileName));

        var tool = Path.GetFileName(fileName);
        if (!ElevatedExecutables.Contains(tool, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"'{tool}' is not on WinTune's elevated-executable allowlist, so it will not be started with administrator rights.");

        if (arguments.Any(c => c is '\r' or '\n'))
            throw new ArgumentException("Elevated arguments must not contain line breaks.", nameof(arguments));
        var metacharacter = arguments.FirstOrDefault(c => ShellMetacharacters.Contains(c));
        if (metacharacter != default)
            throw new ArgumentException($"Elevated arguments must not contain the shell metacharacter '{metacharacter}'.", nameof(arguments));

        if (tool.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)
            && !ElevatedMsiexecArguments.IsMatch(arguments))
            throw new InvalidOperationException(
                "msiexec may only be elevated for a validated product-code uninstall; the arguments did not match the allowed shape.");

        var capture = Path.Combine(captureDirectory, captureFileName);
        var inner = $"{Quote(tool)} {arguments} > {Quote(capture)} 2>&1".Trim();
        var commandLine = $"/d /s /c \"{inner}\"";
        if (commandLine.Length > MaxElevatedCommandLineLength)
            throw new InvalidOperationException($"The elevated command line is {commandLine.Length} characters, which exceeds WinTune's {MaxElevatedCommandLineLength}-character safety limit.");

        return new ElevatedLaunchPlan(Path.Combine(Environment.SystemDirectory, "cmd.exe"), commandLine, capture);
    }


    private async Task<ProcessResult> RunElevatedWithCaptureAsync(string fileName, string arguments, DateTimeOffset started, CancellationToken ct)
    {
        var plan = BuildElevationPlan(fileName, arguments, ElevatedCaptureDirectory, $"elevated-{Guid.NewGuid():N}.out");
        PrepareCaptureDirectory(ElevatedCaptureDirectory);
        ClaimCaptureFile(plan.CapturePath);
        _logger.Info("Elevated launch prepared", new { tool = Path.GetFileName(fileName), capture = plan.CapturePath });
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = plan.FileName,
                Arguments = plan.Arguments,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true,
                // A fixed, system-owned working directory stops a planted executable or DLL in an
                // inherited working directory from being picked up by the elevated process.
                WorkingDirectory = Environment.SystemDirectory
            };
            using var process = new Process { StartInfo = psi };
            try
            {
                if (!process.Start()) throw new InvalidOperationException($"Could not elevate {fileName}.");
                await process.WaitForExitAsync(ct);
                var output = await ReadCaptureAsync(plan.CapturePath, ct);
                var result = new ProcessResult(process.ExitCode, output, process.ExitCode == 0 ? string.Empty : output, DateTimeOffset.UtcNow - started);
                _logger.Info("Elevated process complete", new { fileName, result.ExitCode, result.Duration });
                return result;
            }
            catch
            {
                TryKill(process, fileName);
                throw;
            }
        }
        finally
        {
            TryDeleteCapture(plan.CapturePath);
        }
    }

    private void TryKill(Process process, string fileName)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            // Best effort: an elevated child process cannot always be stopped from a non-elevated parent.
            _logger.Warn("Could not stop process after cancellation or timeout", new { fileName, error = ex.Message });
        }
    }

    /// <summary>The per-user, non-temporary location elevated output is captured in; never %TEMP%.</summary>
    internal static string ElevatedCaptureDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinTune", "elevated");

    private static void PrepareCaptureDirectory(string directory)
    {
        var info = new DirectoryInfo(directory);
        if (info.Exists)
        {
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Refusing to capture elevated output in '{directory}' because it is a reparse point.");
            return;
        }
        Directory.CreateDirectory(directory);
    }

    /// <summary>
    /// Reserves the capture file name before the elevated process starts. <see cref="FileMode.CreateNew"/>
    /// fails when anything already exists at that path, so a pre-planted file or link is detected rather
    /// than silently followed, and the elevated child can only write where WinTune chose.
    /// </summary>
    private static void ClaimCaptureFile(string path)
    {
        using var claim = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        claim.SetLength(0);
    }

    private async Task<string> ReadCaptureAsync(string path, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(path)) return string.Empty;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                // The file WinTune claimed became a link while the elevated process ran, so the output is
                // not trustworthy and is discarded instead of being reported as the operation's result.
                _logger.Warn("Elevated output became a reparse point; output was discarded", new { path });
                return string.Empty;
            }
            return await File.ReadAllTextAsync(path, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.Warn("Elevated output could not be read", new { path, error = ex.Message });
            return string.Empty;
        }
    }

    private void TryDeleteCapture(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            // Best effort. A leftover file cannot influence a later operation because every capture name
            // is a fresh GUID and the folder is per-user.
            _logger.Warn("Temporary elevated output could not be deleted", new { path, error = ex.Message });
        }
    }

    private static string Quote(string value) => $"\"{value}\"";
}
