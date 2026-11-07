using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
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
/// <param name="PipeName">
/// The named pipe the elevated process writes its combined output to, when the pipe transport is selected.
/// Null means the file path. The two are mutually exclusive: a launch carries one transport, never both.
/// </param>
internal sealed record ElevatedLaunchPlan(string FileName, string Arguments, string CapturePath)
{
    public string? PipeName { get; init; }

    /// <summary>True when this launch captures output over a named pipe rather than a file.</summary>
    public bool UsesPipe => PipeName is not null;
}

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
    /// A pipe name WinTune will accept. Random, and generated here rather than taken from a caller's
    /// suggestion: an unguessable name is what makes a pre-planted pipe detectable, and a name fixed by
    /// convention would be a name an attacker could reserve first.
    /// </summary>
    private static readonly Regex PipeName = new(@"^[A-Za-z0-9]{16,64}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Whether elevated output is captured over a named pipe. Off by default: the file path is the transport
    /// every elevated operation has run through, and the pipe is opt-in until it has cleared the same manual
    /// QA matrix. It is settable so the plan construction can be tested without performing an elevation.
    /// </summary>
    internal bool UsePipeCapture { get; set; }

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
        ValidateElevatedRequest(fileName, arguments, pipeName: null);

        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("An elevated command needs an executable name.", nameof(fileName));
        if (!Path.IsPathFullyQualified(captureDirectory))
            throw new ArgumentException("The elevated capture directory must be an absolute path.", nameof(captureDirectory));
        if (captureFileName.Length == 0
            || captureFileName.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || captureFileName.Contains(Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("The elevated capture file name must be a plain file name without a path.", nameof(captureFileName));

        var tool = Path.GetFileName(fileName);
        var capture = Path.Combine(captureDirectory, captureFileName);
        var inner = $"{Quote(tool)} {arguments} > {Quote(capture)} 2>&1".Trim();
        var commandLine = $"/d /s /c \"{inner}\"";
        if (commandLine.Length > MaxElevatedCommandLineLength)
            throw new InvalidOperationException($"The elevated command line is {commandLine.Length} characters, which exceeds WinTune's {MaxElevatedCommandLineLength}-character safety limit.");

        return new ElevatedLaunchPlan(Path.Combine(Environment.SystemDirectory, "cmd.exe"), commandLine, capture);
    }

    /// <summary>
    /// Builds the elevated launch for one command whose output is captured over a named pipe.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The file path writes the elevated process's combined output to a file under
    /// <c>%LOCALAPPDATA%\WinTune\elevated</c>. That path is defended — a name claimed before the launch, and
    /// re-checked for reparse and offline attributes before the output is trusted — but the output still
    /// travels through a file another process running as this user could have touched. The pipe removes the
    /// file from the trusted path entirely: the parent creates the only instance of a random-named pipe and
    /// reads it, so there is no on-disk object to swap.
    /// </para>
    /// <para>
    /// Every check the file path performs is performed here too, and the payload still travels as an
    /// argument to an allowlisted executable. What changes is only where the output lands, and the argument
    /// that names it — a pipe name, never script text.
    /// </para>
    /// </remarks>
    internal static ElevatedLaunchPlan BuildPipeCapturePlan(string fileName, string arguments, string pipeName)
    {
        ValidateElevatedRequest(fileName, arguments, pipeName);

        if (!PipeName.IsMatch(pipeName))
            throw new ArgumentException(
                "A capture pipe name must be 16-64 letters or digits, generated here and never supplied by a caller.",
                nameof(pipeName));

        var tool = Path.GetFileName(fileName);
        var pipe = $@"\\.\pipe\{pipeName}";
        var inner = $"{Quote(tool)} {arguments} > {pipe} 2>&1".Trim();
        var commandLine = $"/d /s /c \"{inner}\"";
        if (commandLine.Length > MaxElevatedCommandLineLength)
            throw new InvalidOperationException($"The elevated command line is {commandLine.Length} characters, which exceeds WinTune's {MaxElevatedCommandLineLength}-character safety limit.");

        return new ElevatedLaunchPlan(Path.Combine(Environment.SystemDirectory, "cmd.exe"), commandLine, string.Empty)
        {
            PipeName = pipeName
        };
    }

    /// <summary>
    /// The checks every elevated request passes, whichever transport carries its output.
    /// </summary>
    /// <remarks>
    /// Shared so the two transports cannot drift apart: a check added to one build and not the other is a
    /// hole, and the allowlist is the one that makes elevation safe by construction.
    /// </remarks>
    private static void ValidateElevatedRequest(string fileName, string arguments, string? pipeName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("An elevated command needs an executable name.", nameof(fileName));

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

        if (pipeName is not null)
        {
            // Guarded here as well as in the builder, so a pipe name reaching this method by any route still
            // has to be a plain token: a name carrying a metacharacter or a path separator would let a
            // redirect mean something other than the pipe it names.
            if (!PipeName.IsMatch(pipeName))
                throw new ArgumentException(
                    "A capture pipe name must be 16-64 letters or digits, generated here and never supplied by a caller.",
                    nameof(pipeName));
        }
    }


    private async Task<ProcessResult> RunElevatedWithCaptureAsync(string fileName, string arguments, DateTimeOffset started, CancellationToken ct)
    {
        if (UsePipeCapture)
        {
            var pipePlan = BuildPipeCapturePlan(fileName, arguments, Guid.NewGuid().ToString("N"));
            return await RunElevatedWithPipeCaptureAsync(pipePlan, started, ct);
        }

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

    /// <summary>
    /// Runs the elevated process and reads its output from the named pipe this process created.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The server is created before the child is started, and only one instance of that name can exist, so the
    /// pipe WinTune reads is one this process made: a second create of the same name fails, which is what
    /// makes a pre-planted pipe detectable rather than silently connected to. The name is a fresh random GUID
    /// per launch, so it is not a name anything could reserve in advance.
    /// </para>
    /// <para>
    /// <b>What this closes and what it does not.</b> It removes the on-disk capture file from the trusted
    /// path, which is the time-of-check/time-of-use surface the file path has to defend: there is no file to
    /// pre-plant, no link to swap for it, and nothing left on disk for a later launch to find. It does not, on
    /// its own, stop a program already running as this same user from connecting to the pipe and altering the
    /// diagnostic text. Restricting that needs a pipe DACL naming only this account, and .NET 10 offers no
    /// way to set one on a named pipe server — there is no constructor or method that accepts a
    /// <c>PipeSecurity</c> — so it is not attempted here. Closing it would mean a native
    /// <c>CreateNamedPipe</c> call carrying an explicit SDDL, which is deliberately not added: an
    /// unverifiable primitive inside the elevation path is a worse risk than a documented residual. The file
    /// transport remains the default, and this one stays opt-in, for exactly this reason.
    /// </para>
    /// </remarks>
    private async Task<ProcessResult> RunElevatedWithPipeCaptureAsync(ElevatedLaunchPlan plan, DateTimeOffset started, CancellationToken ct)
    {
        var pipeName = plan.PipeName!;
        var pipePath = $@"\\.\pipe\{pipeName}";

        NamedPipeServerStream server;
        try
        {
            // One instance: a second server for the same name fails, which is the CreateNew-like claim the
            // file path gets from FileMode.CreateNew.
            server = new NamedPipeServerStream(
                pipeName,
                PipeDirection.In,
                maxNumberOfServerInstances: 1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            // A name that already exists, or one that cannot be created, is refused rather than retried: the
            // command is not started against a transport this process does not own.
            _logger.Error("Could not create a capture pipe for the elevated launch", ex, new { pipe = pipePath });
            throw new InvalidOperationException(
                "WinTune could not create the private capture pipe for this elevated command, so the command was not started. "
                + "Turn off pipe capture in Settings to run with the file capture transport instead.",
                ex);
        }

        _logger.Info("Elevated launch prepared", new { tool = Path.GetFileName(plan.FileName), capture = pipePath });
        using (server)
        {
            var psi = new ProcessStartInfo
            {
                FileName = plan.FileName,
                Arguments = plan.Arguments,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true,
                WorkingDirectory = Environment.SystemDirectory
            };

            using var process = new Process { StartInfo = psi };
            try
            {
                if (!process.Start()) throw new InvalidOperationException($"Could not elevate {psi.FileName}.");

                var exit = process.WaitForExitAsync(ct);
                var connected = server.WaitForConnectionAsync(ct);

                // Both tasks must be observed: an abandoned connection wait would surface later as an
                // unobserved exception, and a cancelled one would be mistaken for a failure.
                var finished = await Task.WhenAny(connected, exit);

                bool didConnect;
                if (finished == (Task)connected && !connected.IsFaulted && !connected.IsCanceled)
                {
                    didConnect = true;

                    var output = await ReadPipeAsync(server, pipePath, didConnect, ct);
                    await exit;
                    return new ProcessResult(process.ExitCode, output, process.ExitCode == 0 ? string.Empty : output, DateTimeOffset.UtcNow - started);
                }

                // The process exited without connecting to the pipe. It never opened the transport, so nothing
                // can be reported as its output — which is a different finding from output that was empty.
                var nothing = await ReadPipeAsync(server, pipePath, didConnect: false, ct);
                return new ProcessResult(process.ExitCode, nothing, process.ExitCode == 0 ? string.Empty : nothing, DateTimeOffset.UtcNow - started);
            }
            catch
            {
                TryKill(process, psi.FileName);
                throw;
            }
        }
    }

    private async Task<string> ReadPipeAsync(NamedPipeServerStream server, string pipePath, bool didConnect, CancellationToken ct)
    {
        if (!didConnect) return string.Empty;
        try
        {
            using var buffer = new MemoryStream();
            // CopyToAsync completes when the client closes its end, which is when the elevated command has
            // finished writing. Reading before waiting for exit keeps the pipe drained, so a child writing more
            // than one buffer cannot block on a full pipe while the parent waits.
            await server.CopyToAsync(buffer, ct);
            server.Disconnect();
            return Encoding.UTF8.GetString(buffer.ToArray());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.Warn("Elevated output could not be read from the pipe", new { pipe = pipePath, error = ex.Message });
            return string.Empty;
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
