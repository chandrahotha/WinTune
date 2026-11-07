using WinTune.Infrastructure;

namespace WinTune.Tests;

/// <summary>
/// The named-pipe capture plan. Like the elevation tests, nothing here elevates anything: these assert the
/// launch Windows is asked to perform, because the properties worth protecting are properties of that plan.
/// </summary>
/// <remarks>
/// The pipe transport exists to take an on-disk file out of the trusted path. What must not change while that
/// happens is the rest of the boundary: the allowlist, the payload-as-argument shape, the metacharacter and
/// line-break rules, the msiexec shape, and the command-line limit. Those are asserted here for the pipe plan
/// exactly as the file tests assert them for the file plan, so the two transports cannot drift.
/// </remarks>
public sealed class PipeCapturePlanTests
{
    private const string PipeName = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void ThePipePlanCarriesThePayloadAsAnArgumentAndNeverAsAScriptFile()
    {
        var plan = ProcessRunner.BuildPipeCapturePlan("powershell.exe", "-NoProfile -EncodedCommand QUJDRA==", PipeName);

        Assert.Contains("-NoProfile -EncodedCommand QUJDRA==", plan.Arguments, StringComparison.Ordinal);
        Assert.DoesNotContain(".cmd", plan.Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".bat", plan.Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".ps1", plan.Arguments, StringComparison.OrdinalIgnoreCase);
        // No file path at all: the output goes to a pipe, which is the point of the transport.
        Assert.DoesNotContain(".out", plan.Arguments, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ThePipePlanRedirectsToThePipeAndNothingElse()
    {
        var plan = ProcessRunner.BuildPipeCapturePlan("sfc.exe", "/scannow", PipeName);

        Assert.Contains($@"\\.\pipe\{PipeName}", plan.Arguments, StringComparison.Ordinal);
        Assert.True(plan.UsesPipe);
        Assert.Equal(PipeName, plan.PipeName);
        // A launch carries one transport, never both: a file capture plus a pipe would leave a file on disk
        // whose contents nobody checked.
        Assert.Equal(string.Empty, plan.CapturePath);
    }

    [Fact]
    public void ThePipePlanUsesTheSameAbsoluteAllowlistedLauncher()
    {
        var plan = ProcessRunner.BuildPipeCapturePlan("DISM.exe", "/Online /Cleanup-Image /StartComponentCleanup", PipeName);

        Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), plan.FileName);
        Assert.StartsWith("/d /s /c ", plan.Arguments, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("notepad.exe")]
    [InlineData("powershell_ise.exe")]
    [InlineData("bash.exe")]
    public void ThePipePlanRefusesExecutablesOutsideTheAllowlist(string tool)
    {
        Assert.ThrowsAny<Exception>(() =>
            ProcessRunner.BuildPipeCapturePlan(tool, "/whatever", PipeName));
    }

    [Theory]
    [InlineData("/Online && whoami")]
    [InlineData("/Online | findstr x")]
    [InlineData("/Online < file")]
    [InlineData("/Online > file")]
    [InlineData("/Online%TEMP%")]
    [InlineData("/Online & calc")]
    public void ThePipePlanRefusesShellMetacharactersInArguments(string arguments)
    {
        Assert.Throws<ArgumentException>(() =>
            ProcessRunner.BuildPipeCapturePlan("DISM.exe", arguments, PipeName));
    }

    [Fact]
    public void ThePipePlanRefusesLineBreaksInArguments()
    {
        Assert.Throws<ArgumentException>(() =>
            ProcessRunner.BuildPipeCapturePlan("DISM.exe", "/Online\nDISM.exe /ResetBase", PipeName));
    }

    [Fact]
    public void ThePipePlanRefusesACapturePipeNameThatIsNotAPlainToken()
    {
        // A name carrying a separator or metacharacter would let the redirect mean somewhere else, and a
        // fixed-by-convention name would be one an attacker could reserve first.
        foreach (var name in new[] { "", "short", "has space", "has/slash", "has>pipe", new string('a', 65) })
        {
            Assert.Throws<ArgumentException>(() =>
                ProcessRunner.BuildPipeCapturePlan("sfc.exe", "/scannow", name));
        }
    }

    [Fact]
    public void APlainPipeNameWithinTheLengthRangeIsAccepted()
    {
        foreach (var name in new[] { "abcdef1234567890", new string('a', 64) })
        {
            var plan = ProcessRunner.BuildPipeCapturePlan("sfc.exe", "/scannow", name);
            Assert.Equal(name, plan.PipeName);
        }
    }

    [Fact]
    public void ThePipePlanRefusesCommandLinesBeyondTheSafetyLimit()
    {
        var oversized = "-NoProfile " + new string('A', ProcessRunner.MaxElevatedCommandLineLength);

        Assert.Throws<InvalidOperationException>(() =>
            ProcessRunner.BuildPipeCapturePlan("powershell.exe", oversized, PipeName));
    }

    [Fact]
    public void MsiexecIsStillShapeConstrainedOverThePipe()
    {
        // The allowlist constrains the binary; the shape constraint constrains what it is asked to do. Moving
        // the transport must not move either.
        Assert.Throws<InvalidOperationException>(() =>
            ProcessRunner.BuildPipeCapturePlan("msiexec.exe", "/x {GUID} /qb", PipeName));

        var plan = ProcessRunner.BuildPipeCapturePlan(
            "msiexec.exe",
            "/x {01234567-89AB-CDEF-0123-456789ABCDEF} /qn /norestart",
            PipeName);
        Assert.True(plan.UsesPipe);
    }

    [Fact]
    public void ThePipeTransportIsOffUnlessItIsAskedFor()
    {
        // The default must stay the file path: the pipe is opt-in until it has cleared the same manual QA
        // matrix the file path cleared, and a build that flipped the default would change every elevated
        // repair at once.
        var runner = new ProcessRunner(new JsonlLogger(Path.Combine(Path.GetTempPath(), $"pipe-default-{Guid.NewGuid():N}.jsonl")));

        Assert.False(runner.UsePipeCapture);
    }

    [Fact]
    public void TheFilePlanAndThePipePlanRunTheSameValidation()
    {
        // Both transports refuse the same things. If a new check is added to one and not the other, that is
        // a hole, and this pair pins it.
        var fileThrows = Assert.ThrowsAny<Exception>(() =>
            ProcessRunner.BuildElevationPlan("notepad.exe", "/whatever", Path.GetTempPath(), "capture.out"));
        var pipeThrows = Assert.ThrowsAny<Exception>(() =>
            ProcessRunner.BuildPipeCapturePlan("notepad.exe", "/whatever", PipeName));

        Assert.Equal(fileThrows.GetType(), pipeThrows.GetType());
    }
}
