using System.Text;

namespace WinTune.Infrastructure;

public sealed class PowerShellRunner
{
    private readonly IProcessExecutor _runner;

    /// <summary>
    /// Wraps an <see cref="IProcessExecutor"/> so that callers depending on PowerShell can be exercised
    /// against a scripted executor in tests without spawning a real powershell.exe process.
    /// </summary>
    public PowerShellRunner(IProcessExecutor runner) => _runner = runner;

    public Task<ProcessResult> RunAsync(string script, bool runAsAdmin = false, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var args = $"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -EncodedCommand {encoded}";
        return _runner.RunAsync("powershell.exe", args, runAsAdmin, ct, timeout);
    }
}
