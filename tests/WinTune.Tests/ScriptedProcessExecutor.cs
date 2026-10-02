using System.Text;
using WinTune.Infrastructure;

namespace WinTune.Tests;

/// <summary>
/// An <see cref="IProcessExecutor"/> that returns scripted results instead of starting real processes.
/// This lets the destructive remediation paths (DISM/SFC orchestration, service restarts, Windows Update
/// store staging) be exercised and asserted without modifying the machine running the tests.
/// </summary>
internal sealed class ScriptedProcessExecutor : IProcessExecutor
{
    private readonly List<Invocation> _invocations = [];
    private readonly Func<string, string, ProcessResult> _respond;

    /// <param name="respond">Receives the executable name and, for powershell.exe, the decoded script.</param>
    internal ScriptedProcessExecutor(Func<string, string, ProcessResult> respond) => _respond = respond;

    internal IReadOnlyList<Invocation> Invocations { get { lock (_invocations) return _invocations.ToArray(); } }

    public Task<ProcessResult> RunAsync(string fileName, string arguments, bool runAsAdmin = false, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        ct.ThrowIfCancellationRequested();
        var script = DecodePowerShell(arguments);
        lock (_invocations) _invocations.Add(new Invocation(fileName, arguments, script, runAsAdmin));
        return Task.FromResult(_respond(fileName, script));
    }

    /// <summary>True when the named executable was invoked elevated with an argument containing <paramref name="fragment"/>.</summary>
    internal bool WasRunElevated(string fileName, string fragment) =>
        Invocations.Any(i => i.RunAsAdmin && Matches(i, fileName, fragment));

    internal int CountOf(string fileName, string fragment) => Invocations.Count(i => Matches(i, fileName, fragment));

    /// <summary>Position of the first matching invocation, or -1. Used to assert command ordering.</summary>
    internal int IndexOf(string fileName, string fragment)
    {
        var list = Invocations;
        for (var i = 0; i < list.Count; i++)
            if (Matches(list[i], fileName, fragment)) return i;
        return -1;
    }

    /// <summary>The commands in the order they were attempted, as "exe firstArg".</summary>
    internal IReadOnlyList<string> Order => Invocations.Select(i => $"{i.FileName} {FirstToken(i.Arguments)}").ToArray();

    private static bool Matches(Invocation invocation, string fileName, string fragment) =>
        invocation.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase)
        && (invocation.Arguments.Contains(fragment, StringComparison.OrdinalIgnoreCase)
            || invocation.Script.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    private static string FirstToken(string arguments)
    {
        var text = arguments.Trim();
        var index = text.IndexOf(' ');
        return index < 0 ? text : text[..index];
    }

    /// <summary>Extracts the script text from a <c>-EncodedCommand</c> argument list, or returns the raw arguments.</summary>
    private static string DecodePowerShell(string arguments)
    {
        const string marker = "-EncodedCommand ";
        var index = arguments.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return arguments;
        var encoded = arguments[(index + marker.Length)..].Trim();
        try { return Encoding.Unicode.GetString(Convert.FromBase64String(encoded)); }
        catch (FormatException) { return arguments; }
        catch (ArgumentException) { return arguments; }
    }

    internal static ProcessResult Ok(string standardOutput = "") => new(0, standardOutput, string.Empty, TimeSpan.Zero);
    internal static ProcessResult Fail(int exitCode = 1, string standardError = "scripted failure") => new(exitCode, string.Empty, standardError, TimeSpan.Zero);

    internal sealed record Invocation(string FileName, string Arguments, string Script, bool RunAsAdmin);
}

/// <summary>Builds scripted <c>Get-Service</c> JSON for the service-verification paths.</summary>
internal static class ServiceStatusJson
{
    /// <summary>Emits the same shape that <c>Select-Object Name,DisplayName,Status,StartType | ConvertTo-Json</c> produces.</summary>
    internal static string For(params (string Name, string Status)[] services) => For("Automatic", services);

    internal static string For(string startType, params (string Name, string Status)[] services)
    {
        var rows = services.Select(s =>
            $"{{\"Name\":\"{s.Name}\",\"DisplayName\":\"{s.Name}\",\"Status\":\"{s.Status}\",\"StartType\":\"{startType}\"}}");
        return "[" + string.Join(",", rows) + "]";
    }

    /// <summary>The minimal shape consumed by <see cref="WinTune.Services.RepairService.ParseServiceStatuses"/>.</summary>
    internal static string Minimal(params (string Name, string Status)[] services) =>
        "[" + string.Join(",", services.Select(s => $"{{\"Name\":\"{s.Name}\",\"Status\":\"{s.Status}\"}}")) + "]";
}
