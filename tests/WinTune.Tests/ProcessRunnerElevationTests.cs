using WinTune.Infrastructure;

namespace WinTune.Tests;

/// <summary>
/// Locks down the elevated launch path. Nothing here elevates anything: the tests assert the plan that
/// Windows is asked to run, which is exactly where the previous design went wrong — the privileged payload
/// was written to a file the non-elevated caller could still replace before Windows ran it as administrator.
/// </summary>
public sealed class ProcessRunnerElevationTests
{
    private static readonly string CaptureDirectory = Path.Combine(Path.GetTempPath(), "WinTune-Elevation-Tests");

    [Fact]
    public void BuildElevationPlan_UsesAnAbsoluteAllowlistedWindowsLauncher()
    {
        var plan = ProcessRunner.BuildElevationPlan("powershell.exe", "-NoProfile", CaptureDirectory, "capture.out");

        // An absolute launcher path stops a planted cmd.exe (or an App Paths hijack) from being elevated.
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), plan.FileName);
        Assert.StartsWith("/d /s /c ", plan.Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildElevationPlan_CarriesThePayloadAsAnArgumentAndNeverAsAScriptFile()
    {
        const string payload = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -EncodedCommand QUJDRA==";

        var plan = ProcessRunner.BuildElevationPlan("powershell.exe", payload, CaptureDirectory, "capture.out");

        Assert.Contains(payload, plan.Arguments, StringComparison.Ordinal);
        // The removed design wrote the payload into a WinTune-<guid>.cmd file under %TEMP% and ran that file.
        Assert.DoesNotContain(".cmd", plan.Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".bat", plan.Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".ps1", plan.Arguments, StringComparison.OrdinalIgnoreCase);
        // The only file path in the plan is the capture file WinTune claimed; the payload itself is data.
        var filePaths = plan.Arguments.Split('"').Where(part => part.EndsWith(".out", StringComparison.OrdinalIgnoreCase)).ToArray();
        string[] expectedPaths = [plan.CapturePath];
        Assert.Equal(expectedPaths, filePaths);
    }

    [Fact]
    public void BuildElevationPlan_PlacesCaptureInsideTheChosenPrivateDirectory()
    {
        var plan = ProcessRunner.BuildElevationPlan("sfc.exe", "/scannow", CaptureDirectory, "capture.out");

        Assert.Equal(Path.Combine(CaptureDirectory, "capture.out"), plan.CapturePath);
        Assert.Contains(plan.CapturePath, plan.Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void ElevatedCaptureDirectory_IsPerUserAndNotTheSharedTemporaryDirectory()
    {
        var capture = ProcessRunner.ElevatedCaptureDirectory;

        Assert.True(Path.IsPathFullyQualified(capture));
        Assert.Contains("WinTune", capture, StringComparison.OrdinalIgnoreCase);
        Assert.False(capture.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase),
            "Elevated output must not be captured in %TEMP%, which can be redirected to a shared location.");
    }

    [Theory]
    [InlineData("C:\\Tools\\winrar.exe")]
    [InlineData("curl.exe")]
    [InlineData("cmd.exe")]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildElevationPlan_RefusesExecutablesOutsideTheAllowlist(string tool)
    {
        Assert.ThrowsAny<Exception>(() => ProcessRunner.BuildElevationPlan(tool, "/whatever", CaptureDirectory, "capture.out"));
    }

    [Theory]
    [InlineData("/a & echo pwned")]
    [InlineData("/a | echo pwned")]
    [InlineData("/a > C:\\important.txt")]
    [InlineData("/a %TEMP%\\payload.exe")]
    [InlineData("/a ^b")]
    [InlineData("/a (b)")]
    [InlineData("/a \"quoted\"")]
    [InlineData("/a !delayed!")]
    public void BuildElevationPlan_RefusesShellMetacharactersInArguments(string arguments)
    {
        Assert.Throws<ArgumentException>(() => ProcessRunner.BuildElevationPlan("DISM.exe", arguments, CaptureDirectory, "capture.out"));
    }

    [Fact]
    public void BuildElevationPlan_RefusesLineBreaksInArguments()
    {
        Assert.Throws<ArgumentException>(() => ProcessRunner.BuildElevationPlan("DISM.exe", "/Online\nDISM.exe /ResetBase", CaptureDirectory, "capture.out"));
        Assert.Throws<ArgumentException>(() => ProcessRunner.BuildElevationPlan("DISM.exe", "/Online\r\nDISM.exe /ResetBase", CaptureDirectory, "capture.out"));
    }

    [Theory]
    [InlineData(@"..\escape.out")]
    [InlineData("sub/escape.out")]
    [InlineData(@"C:\Windows\Temp\escape.out")]
    public void BuildElevationPlan_RefusesCaptureNamesThatEscapeTheDirectory(string captureFileName)
    {
        Assert.Throws<ArgumentException>(() => ProcessRunner.BuildElevationPlan("DISM.exe", "/Online", CaptureDirectory, captureFileName));
    }

    [Fact]
    public void BuildElevationPlan_RefusesCommandLinesBeyondTheSafetyLimit()
    {
        // cmd.exe truncates near 8191 characters; a truncated script would be half-executed as administrator.
        var oversized = new string('a', ProcessRunner.MaxElevatedCommandLineLength);

        var error = Assert.Throws<InvalidOperationException>(() => ProcessRunner.BuildElevationPlan("powershell.exe", oversized, CaptureDirectory, "capture.out"));
        Assert.Contains("safety limit", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ElevatedExecutables_IsPinnedSoAddingAToolIsADeliberateChange()
    {
        string[] expected = ["powershell.exe", "DISM.exe", "sfc.exe", "net.exe", "netsh.exe", "ipconfig.exe", "defrag.exe", "msiexec.exe"];

        Assert.Equal(expected, ProcessRunner.ElevatedExecutables);
    }

    [Fact]
    public async Task PowerShellRunner_ElevatedPayload_StaysAnArgumentAndNeverBecomesExecutable()
    {
        var executor = new ScriptedProcessExecutor((_, _) => ScriptedProcessExecutor.Ok());
        var ps = new PowerShellRunner(executor);

        await ps.RunAsync("Write-Output 'hello'", runAsAdmin: true);

        var invocation = Assert.Single(executor.Invocations);
        Assert.True(invocation.RunAsAdmin);
        Assert.Equal("powershell.exe", invocation.FileName);

        // The whole point: the command that used to be written to a .cmd file now yields an allowlisted plan
        // whose payload lives inside the argument list instead of inside a file.
        var plan = ProcessRunner.BuildElevationPlan(invocation.FileName, invocation.Arguments, CaptureDirectory, "capture.out");
        Assert.Contains("-EncodedCommand ", plan.Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".cmd", plan.Arguments, StringComparison.OrdinalIgnoreCase);
    }
}
