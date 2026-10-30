using WinTune.Infrastructure;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// The boundary between a registry uninstall string and a process WinTune is willing to start.
/// </summary>
/// <remarks>
/// The uninstall registry is user-writable, so every value here is untrusted input. These tests pin the two
/// properties that make the boundary defensible: only a validated product-code MSI is ever elevated, and an
/// ambiguous or interpreter-shaped command is refused with a reason rather than guessed at.
/// </remarks>
public sealed class UninstallCommandPolicyTests
{
    private const string ProductCode = "{90160000-008C-0000-1000-0000000FF1CE}";
    private static string CaptureDirectory => Path.GetTempPath();

    private static InstalledApp App(
        string uninstall,
        string? quiet = null,
        AppInstallScope scope = AppInstallScope.Machine,
        AppSource source = AppSource.Win32,
        string name = "Contoso Thing") =>
        new(name, "1.0.0", "Contoso", null, null, uninstall, quiet, null, source)
        {
            InstallScope = scope
        };

    [Fact]
    public void AMachineMsiIsReducedToAProductCodeUninstallAndElevated()
    {
        var plan = UninstallCommandPolicy.PlanFor(App($"MsiExec.exe /I{ProductCode}"));

        Assert.True(plan.CanRun);
        Assert.True(plan.RequiresElevation);
        Assert.True(plan.IsSilent);
        Assert.Equal("msiexec.exe", plan.FileName);
        Assert.Equal($"/x {ProductCode} /qn /norestart", plan.Arguments);
        Assert.Equal($"msiexec.exe /x {ProductCode} /qn /norestart", plan.Display);
    }

    [Fact]
    public void APerUserMsiIsNotElevated()
    {
        var plan = UninstallCommandPolicy.PlanFor(
            App($"MsiExec.exe /X{ProductCode}", scope: AppInstallScope.CurrentUser));

        Assert.True(plan.CanRun);
        Assert.False(plan.RequiresElevation);
        Assert.Equal($"/x {ProductCode} /qn /norestart", plan.Arguments);
    }

    [Fact]
    public void MsiArgumentsThatAreNotAProductCodeUninstallAreRefused()
    {
        // msiexec can install, repair, patch and publish, including from a URL. Allowing the binary without
        // constraining the arguments would restore arbitrary elevated execution.
        var plan = UninstallCommandPolicy.PlanFor(App("MsiExec.exe /i https://example.invalid/package.msi"));

        Assert.False(plan.CanRun);
        Assert.Contains("product code", plan.RejectReason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnMsixPackageBecomesAQuotedPowerShellRemoval()
    {
        var plan = UninstallCommandPolicy.PlanFor(
            App(string.Empty, source: AppSource.Msix, name: "Contoso.App"));

        Assert.True(plan.CanRun);
        Assert.Equal(UninstallCommandKind.PowerShell, plan.Kind);
        Assert.False(plan.RequiresElevation);
        Assert.Equal("Remove-AppxPackage -Package 'Contoso.App'", plan.Arguments);
    }

    [Theory]
    [InlineData("Contoso.App'; Remove-Item C:\\ -Recurse")]
    [InlineData("Contoso App")]
    [InlineData("")]
    public void AnInvalidMsixPackageIdentityIsRefused(string name)
    {
        var plan = UninstallCommandPolicy.PlanFor(
            App(string.Empty, source: AppSource.Msix, name: name));

        Assert.False(plan.CanRun);
    }

    [Fact]
    public void AVendorExecutableIsNeverElevatedEvenForAMachineScopeRegistration()
    {
        var plan = UninstallCommandPolicy.PlanFor(App(@"C:\setup\uninstall.exe /S"));

        Assert.True(plan.CanRun);
        Assert.False(plan.RequiresElevation);
        Assert.Equal("C:\\setup\\uninstall.exe", plan.FileName);
        Assert.Equal("/S", plan.Arguments);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\cmd.exe /c whoami")]
    [InlineData(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -Command whoami")]
    [InlineData(@"C:\Windows\System32\rundll32.exe shell32.dll,Control_RunDLL")]
    [InlineData(@"C:\Windows\System32\wscript.exe script.vbs")]
    public void AnInterpreterOrHostIsRefusedRatherThanStartedOnAProgramsBehalf(string command)
    {
        var plan = UninstallCommandPolicy.PlanFor(App(command));

        Assert.False(plan.CanRun);
        Assert.Contains("interpreter", plan.RejectReason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AQuotedExecutablePathWithSpacesIsAccepted()
    {
        var plan = UninstallCommandPolicy.PlanFor(App(@"""C:\Program Files\Contoso\uninstall.exe"" /S"));

        Assert.True(plan.CanRun);
        Assert.Equal("C:\\Program Files\\Contoso\\uninstall.exe", plan.FileName);
        Assert.Equal("/S", plan.Arguments);
    }

    [Fact]
    public void AnUnquotedPathWithSpacesIsRefusedRatherThanSplitAtTheWrongSpace()
    {
        var plan = UninstallCommandPolicy.PlanFor(App(@"C:\Program Files\Contoso\uninstall.exe /S"));

        Assert.False(plan.CanRun);
    }

    [Theory]
    [InlineData(@"C:\setup\uninstall.exe /S & calc.exe")]
    [InlineData(@"C:\setup\uninstall.exe /S | calc.exe")]
    [InlineData(@"C:\setup\uninstall.exe /S > out.txt")]
    [InlineData(@"C:\setup\uninstall.exe /S %TEMP%")]
    public void ShellMetacharactersInArgumentsAreRefused(string command)
    {
        var plan = UninstallCommandPolicy.PlanFor(App(command));

        Assert.False(plan.CanRun);
    }

    [Fact]
    public void ALineBreakIsRefused()
    {
        var plan = UninstallCommandPolicy.PlanFor(App("C:\\setup\\uninstall.exe /S\r\ncalc.exe"));

        Assert.False(plan.CanRun);
    }

    [Fact]
    public void ARelativeExecutableIsRefused()
    {
        var plan = UninstallCommandPolicy.PlanFor(App(@"setup.exe /S"));

        Assert.False(plan.CanRun);
        Assert.Contains("absolute", plan.RejectReason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnUnusableQuietCommandFallsBackToTheNormalCommandWithoutInventingSilence()
    {
        // "/S" is a switch, not a command. Using it as the whole command would start nothing at all.
        var plan = UninstallCommandPolicy.PlanFor(
            App(@"C:\setup\uninstall.exe", quiet: "/S"));

        Assert.True(plan.CanRun);
        Assert.False(plan.IsSilent);
        Assert.Equal("C:\\setup\\uninstall.exe", plan.FileName);
    }

    [Fact]
    public void AProgramWithNoCommandIsRefusedWithAReason()
    {
        var plan = UninstallCommandPolicy.PlanFor(App(string.Empty));

        Assert.False(plan.CanRun);
        Assert.Contains("No uninstall command", plan.RejectReason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheDisplayFormIsTheCommandThatActuallyRuns()
    {
        var plan = UninstallCommandPolicy.PlanFor(App(@"C:\setup\uninstall.exe /S"));

        Assert.Equal($"{plan.FileName} {plan.Arguments}".Trim(), plan.Display);
    }

    [Fact]
    public void TheElevatedBoundaryRefusesArbitraryMsiexecArguments()
    {
        Assert.Throws<InvalidOperationException>(() =>
            ProcessRunner.BuildElevationPlan("msiexec.exe", "/i https://example.invalid/package.msi", CaptureDirectory, "capture.out"));

        Assert.Throws<InvalidOperationException>(() =>
            ProcessRunner.BuildElevationPlan("msiexec.exe", "/x {not-a-product-code} /qn", CaptureDirectory, "capture.out"));
    }

    [Fact]
    public void TheElevatedBoundaryAcceptsTheCanonicalProductCodeUninstall()
    {
        var plan = ProcessRunner.BuildElevationPlan(
            "msiexec.exe", $"/x {ProductCode} /qn /norestart", CaptureDirectory, "capture.out");

        Assert.Contains("msiexec.exe", plan.Arguments, StringComparison.OrdinalIgnoreCase);
    }
}
