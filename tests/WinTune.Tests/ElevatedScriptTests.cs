using System.Diagnostics;
using System.Text;
using WinTune.Infrastructure;
using WinTune.Services;
using Xunit.Abstractions;

namespace WinTune.Tests;

/// <summary>
/// The batched repairs run several Windows commands inside one elevated PowerShell session. Two properties
/// have to hold for that to work: every generated script must be syntactically valid PowerShell, and the
/// whole thing must still fit inside the command line Windows will execute elevated (cmd.exe truncates near
/// 8191 characters, and the C-1 change moved the payload from a file into that command line).
/// </summary>
/// <remarks>
/// Both checks are performed against the real PowerShell parser without executing a single repair command.
/// That is not a substitute for running the repairs, but it does catch a malformed script or an oversized
/// payload — the two ways this change could have broken an operation at runtime.
/// </remarks>
public sealed class ElevatedScriptTests
{
    private static readonly string CaptureDirectory = Path.Combine(Path.GetTempPath(), "WinTune-Script-Tests");
    private readonly ITestOutputHelper _output;

    public ElevatedScriptTests(ITestOutputHelper output) => _output = output;

    private static IEnumerable<(string Name, string Script)> GeneratedScripts()
    {
        yield return ("peripheral service restart", PeripheralRepairService.RestartServicesScript(["Audiosrv", "AudioEndpointBuilder", "bthserv", "Spooler"]));
        yield return ("internet repair", NetworkService.InternetRepairScript());
        yield return ("deep network reset", NetworkService.DeepResetScript());
        yield return ("drive optimization", OptimizationService.OptimizeDrivesScript(["C:", "D:"]));
        yield return ("Windows Update service start", RepairService.StartServicesScript(["wuauserv", "bits", "cryptsvc"]));
        yield return ("Windows Update store staging", RepairService.StopServicesAndStageScript(@"C:\Windows\SoftwareDistribution", "SoftwareDistribution.wintune-20260101120000"));
        yield return ("stale store backup pruning", RepairService.PruneStaleStoreBackupsScript(@"C:\Windows", 7));
        yield return ("store backup removal", RepairService.RemoveStoreBackupScript(@"C:\Windows\SoftwareDistribution.wintune-20260101120000"));
        yield return ("store rollback", RepairService.RestoreStoreScript(@"C:\Windows\SoftwareDistribution", @"C:\Windows\SoftwareDistribution.wintune-20260101120000"));
    }

    [Fact]
    public void EveryElevatedScript_FitsInsideTheElevatedCommandLineLimit()
    {
        var worst = ("(none)", 0);
        foreach (var (name, script) in GeneratedScripts())
        {
            var arguments = EncodeAsPowerShellArguments(script);

            // BuildElevationPlan throws when the command line would exceed WinTune's safety limit, so a script
            // that grew too large fails here instead of being silently truncated on a real machine.
            var plan = ProcessRunner.BuildElevationPlan("powershell.exe", arguments, CaptureDirectory, "capture.out");

            Assert.Contains("-EncodedCommand ", plan.Arguments, StringComparison.OrdinalIgnoreCase);
            if (plan.Arguments.Length > worst.Item2) worst = (name, plan.Arguments.Length);
        }

        // Printed so the headroom is visible in CI logs and a shrinking one is noticed before it breaks.
        _output.WriteLine($"Worst elevated command line: {worst.Item2} of {ProcessRunner.MaxElevatedCommandLineLength} characters ({worst.Item1}).");
        Assert.True(worst.Item2 <= ProcessRunner.MaxElevatedCommandLineLength, $"{worst.Item1} exceeded the command-line limit.");
    }

    [Fact]
    public void EveryElevatedScript_ParsesAsValidPowerShell()
    {
        var failures = new List<string>();
        foreach (var (name, script) in GeneratedScripts())
        {
            var errors = PowerShellParseErrors(script);
            if (errors.Count > 0) failures.Add($"{name}: {string.Join(" | ", errors)}");
        }

        Assert.Empty(failures);
    }

    private static string EncodeAsPowerShellArguments(string script) =>
        $"-NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -EncodedCommand {Convert.ToBase64String(Encoding.Unicode.GetBytes(script))}";

    /// <summary>Feeds a script to the PowerShell parser and returns the syntax errors it reports.</summary>
    private static IReadOnlyList<string> PowerShellParseErrors(string script)
    {
        const string parser =
            "$tokens=$null; $errors=$null; " +
            "[void][System.Management.Automation.Language.Parser]::ParseInput([Console]::In.ReadToEnd(), [ref]$tokens, [ref]$errors); " +
            "$errors | ForEach-Object { $_.Message }";

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoLogo -NoProfile -NonInteractive -EncodedCommand {Convert.ToBase64String(Encoding.Unicode.GetBytes(parser))}",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("powershell.exe could not be started for script validation.");
        process.StandardInput.Write(script);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.True(process.ExitCode == 0, $"The PowerShell parser exited with code {process.ExitCode}.");
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
    }
}
