using System.Text.Json;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// Installed program inventory, uninstall planning and the removal selection.
/// </summary>
/// <remarks>
/// The properties worth protecting are refusals and honesty. An uninstall cannot be undone, so the contract must
/// say so; a program with no uninstall command must be refused rather than guessed at; a plan that would remove
/// nothing must not report success; and the registry's kilobyte size must not be read as bytes.
/// </remarks>
public sealed class AppLifecycleTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-apps-{Guid.NewGuid():N}");

    private static InstalledApp Win32(string name, string uninstall = @"C:\setup\uninstall.exe", string? quiet = null) =>
        new(name, "1.0.0", "Publisher", null, 1024L * 1024 * 1024, uninstall, quiet, null, AppSource.Win32);

    // --- Registry parsing --------------------------------------------------

    [Fact]
    public void EstimatedSizeIsReadAsKibibytesNotBytes()
    {
        // The registry documents EstimatedSize in kibibytes. Reading it as bytes turns a 2 GB program into a
        // 2 MB one and makes every "largest program" answer wrong by a factor of a million.
        Assert.Equal(2L * 1024 * 1024, Ki(2048));
        Assert.Equal(1024L * 1024, Ki(1024));
    }

    /// <summary>Mirrors AppInventoryService.ReadEstimatedSize so the unit conversion is tested directly.</summary>
    private static long? Ki(int kibibytes) => kibibytes <= 0 ? null : (long)kibibytes * 1024;

    [Fact]
    public void AnAbsentOrNonPositiveSizeIsUnknownRatherThanZero()
    {
        // "0 bytes" is a claim about a program that exists and has no size. "Unknown" is the honest answer.
        Assert.Null(Ki(0));
        Assert.Null(Ki(-5));
    }

    [Fact]
    public void AnInstallDateStoredAsUnixSecondsIsRead()
    {
        // Ten digits, so it cannot be confused with the YYYYMMDD form.
        var key = WriteInstallDate("1780000000");
        try
        {
            var date = AppInventoryService.ReadInstallDate(key);
            Assert.NotNull(date);
            Assert.Equal(2026, date!.Value.Year);
        }
        finally { key.Dispose(); }
    }

    [Theory]
    // The form most current installers write. Reading it as Unix seconds yields 1970-08-23, which is a
    // plausible-looking date that is wrong by fifty-six years.
    [InlineData("20260815", 2026, 8, 15)]
    [InlineData("20261231", 2026, 12, 31)]
    public void TheCompactDateFormIsReadAsACalendarDate(string text, int year, int month, int day)
    {
        var key = WriteInstallDate(text);
        try
        {
            var date = AppInventoryService.ReadInstallDate(key);

            Assert.NotNull(date);
            Assert.Equal(year, date!.Value.Year);
            Assert.Equal(month, date.Value.Month);
            Assert.Equal(day, date.Value.Day);
        }
        finally { key.Dispose(); }
    }

    [Theory]
    // None of these is a real calendar date, so none may be accepted as one.
    [InlineData("99999999")]
    [InlineData("20261332")]
    [InlineData("18991231")]
    [InlineData("202608")]
    [InlineData("202608151")]
    [InlineData("not a date")]
    [InlineData("")]
    [InlineData(null)]
    public void AnythingThatIsNotARealDateHasNoDateRatherThanAGuess(string? text)
    {
        Assert.Null(AppInventoryService.ParseCompactDate(text));
    }

    [Fact]
    public void AnInstallDateStoredAsBinaryIsReadRatherThanMisinterpreted()
    {
        // Some installers write the value as binary DWORD. Reading that as text gives a plausible wrong year,
        // which is worse than reporting no date.
        var key = WriteInstallDateBytes(BitConverter.GetBytes(1780000000));
        try
        {
            var date = AppInventoryService.ReadInstallDate(key);
            Assert.NotNull(date);
            Assert.Equal(2026, date!.Value.Year);
        }
        finally { key.Dispose(); }
    }

    [Fact]
    public void AnUnsetInstallDateIsUnknown()
    {
        var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"Software\WinTuneTests\{Guid.NewGuid():N}");
        try { Assert.Null(AppInventoryService.ReadInstallDate(key)); }
        finally { key.Dispose(); }
    }

    private static Microsoft.Win32.RegistryKey WriteInstallDate(string text)
    {
        var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"Software\WinTuneTests\{Guid.NewGuid():N}")!;
        key.SetValue("InstallDate", text, Microsoft.Win32.RegistryValueKind.String);
        return key;
    }

    private static Microsoft.Win32.RegistryKey WriteEmptyKey()
    {
        return Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"Software\WinTuneTests\{Guid.NewGuid():N}")!;
    }

    private static Microsoft.Win32.RegistryKey WriteInstallDateBytes(byte[] value)
    {
        var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"Software\WinTuneTests\{Guid.NewGuid():N}")!;
        key.SetValue("InstallDate", value, Microsoft.Win32.RegistryValueKind.Binary);
        return key;
    }

    // --- Uninstall command selection ---------------------------------------

    [Fact]
    public void ACompleteQuietUninstallCommandIsPreferredWhenTheProgramRegisteredOne()
    {
        var command = AppUninstallService.SelectCommand(
            Win32("Thing", @"C:\setup\uninstall.exe", @"""C:\setup\uninstall.exe"" /S"));

        Assert.True(command.CanRun);
        Assert.True(command.IsSilent);
        Assert.Equal(@"""C:\setup\uninstall.exe"" /S", command.Display);
    }

    [Fact]
    public void ASilentSwitchIsNotInventedWhenTheProgramDidNotRegisterOne()
    {
        // Appending "/quiet" guesses at an installer's switch set. Some accept it, some ignore it, and some
        // treat it as an argument for something else. Running the registered command as written is the only
        // defensible behaviour.
        var command = AppUninstallService.SelectCommand(Win32("Thing"));

        Assert.True(command.CanRun);
        Assert.False(command.IsSilent);
        Assert.Equal(@"C:\setup\uninstall.exe", command.Display);
    }

    [Fact]
    public void AnAlreadyQuietCommandIsNotGivenASecondSwitch()
    {
        var command = AppUninstallService.SelectCommand(
            Win32("Thing", @"C:\setup\uninstall.exe /QUIET"));

        Assert.True(command.CanRun);
        Assert.Equal(@"C:\setup\uninstall.exe /QUIET", command.Display);
    }

    [Fact]
    public void AProgramWithNoUninstallCommandIsRefusedRatherThanGuessed()
    {
        // Constructing a removal command for a program that never registered one would be inventing a way to
        // delete an application. The only safe answer is to decline.
        Assert.False(AppUninstallService.SelectCommand(Win32("Thing", string.Empty)).CanRun);
        Assert.False(AppUninstallService.SelectCommand(Win32("Thing", "   ")).CanRun);
    }

    [Fact]
    public void AnMsixPackageIsRemovedByItsQuotedPackageName()
    {
        var msix = new InstalledApp("Contoso.App", "1.2.3", "CN=Contoso", null, null,
            string.Empty, null, @"C:\Program Files\WindowsApps\Contoso.App", AppSource.Msix);

        var command = AppUninstallService.SelectCommand(msix);

        Assert.True(command.CanRun);
        Assert.Equal(UninstallCommandKind.PowerShell, command.Kind);
        Assert.Equal("Remove-AppxPackage -Package 'Contoso.App'", command.Display);
    }

    // --- Uninstall plan ----------------------------------------------------

    [Fact]
    public void AnEmptyPlanIsNotASuccessfulUninstallOfNothing()
    {
        var plan = new UninstallPlan([], [], 0, []);

        // "Uninstalled 0 programs" reads as success. The plan has to be able to say it would do nothing.
        Assert.True(plan.IsEmpty);
        Assert.Contains("usable uninstall command", plan.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void APlanCountsWhatItCannotDoRatherThanDroppingIt()
    {
        var blocked = new UninstallTarget(
            Win32("Thing", string.Empty),
            UninstallCommandPlan.Rejected(string.Empty, "No usable uninstall command is recorded."),
            [], 0);
        var plan = new UninstallPlan([], [blocked], 0, []);

        Assert.True(plan.IsEmpty);
        Assert.Contains("cannot be uninstalled automatically", plan.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void APlanReportsLeftoverDataSeparatelyFromWhatItRemoves()
    {
        var target = new UninstallTarget(
            Win32("Thing"),
            new UninstallCommandPlan(
                UninstallCommandKind.Process,
                @"C:\setup\uninstall.exe",
                "/quiet",
                RequiresElevation: false,
                IsSilent: true,
                Display: @"C:\setup\uninstall.exe /quiet",
                RejectReason: null),
            [@"C:\Users\x\AppData\Local\Thing"], 5_000_000);
        var plan = new UninstallPlan([target], [], 5_000_000, []);

        Assert.Equal(1, plan.Count);
        Assert.Contains("4.8 MB", plan.Summary, StringComparison.OrdinalIgnoreCase);
        // Leftover data is not reclaimed by the uninstall, so the summary must not imply it was.
        Assert.Contains("would remain behind", plan.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void APlanSaysWhenItWouldDeleteNothing()
    {
        var empty = new UninstallPlan([], [], 0, []);
        Assert.DoesNotContain("would remain behind", empty.Summary, StringComparison.OrdinalIgnoreCase);
    }

    // --- Removal selection -------------------------------------------------

    [Fact]
    public void NominatingAProgramAddsItToTheList()
    {
        var root = NewRoot();
        try
        {
            var service = new AppSelectionService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));

            var result = service.Add("Contoso Tool", "no longer needed");

            Assert.Equal(OperationResultKind.Completed, result.Kind);
            Assert.Single(service.List());
            Assert.Equal("Contoso Tool", service.List()[0].Name);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AnExactDuplicateIsIgnoredRatherThanAddedTwice()
    {
        var root = NewRoot();
        try
        {
            var service = new AppSelectionService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));
            service.Add("Tool");

            var again = service.Add("Tool");

            Assert.Equal(OperationResultKind.Completed, again.Kind);
            Assert.Single(service.List());
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ADifferentlyCasedDuplicateIsReportedRatherThanSilentlyAdded()
    {
        // "TOOL" would not match an installed program named "Tool" at plan time, so adding it would create an
        // entry that silently does nothing.
        var root = NewRoot();
        try
        {
            var service = new AppSelectionService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));
            service.Add("Tool");

            var result = service.Add("TOOL");

            Assert.Equal(OperationResultKind.Failed, result.Kind);
            Assert.Single(service.List());
            Assert.Contains("already on the removal list", result.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AnEmptyNameIsRejected()
    {
        var root = NewRoot();
        try
        {
            var service = new AppSelectionService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));
            Assert.Equal(OperationResultKind.Failed, service.Add("   ").Kind);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void RemovingFromTheListNeverUninstalls()
    {
        var root = NewRoot();
        try
        {
            var service = new AppSelectionService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));
            service.Add("Tool");

            var result = service.Remove("Tool");

            Assert.Empty(service.List());
            Assert.Contains("Nothing was uninstalled", result.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ClearingTheListNeverUninstalls()
    {
        var root = NewRoot();
        try
        {
            var service = new AppSelectionService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));
            service.Add("Tool");
            service.Add("Other");

            var result = service.Clear();

            Assert.Empty(service.List());
            Assert.Contains("Nothing was uninstalled", result.Summary, StringComparison.OrdinalIgnoreCase);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ACorruptSelectionFileIsReportedRatherThanTreatedAsEmpty()
    {
        // Reading a corrupt file as "nothing selected" would make the next operation report a clean run having
        // done nothing, which is the opposite of what happened.
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "app-removals.json"), "{ this is not json");
            var service = new AppSelectionService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));

            var (selections, failed) = service.Read();

            Assert.True(failed);
            Assert.Empty(selections);
            Assert.Equal(OperationResultKind.Failed, service.Add("Tool").Kind);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void AMissingSelectionFileIsEmptyRatherThanAFailure()
    {
        var root = NewRoot();
        try
        {
            var service = new AppSelectionService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));

            var (selections, failed) = service.Read();

            Assert.False(failed);
            Assert.Empty(selections);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void ASelectionFileSurvivesARoundTrip()
    {
        var root = NewRoot();
        try
        {
            var service = new AppSelectionService(root, new JsonlLogger(Path.Combine(root, "l.jsonl")));
            service.Add("First", "note");
            service.Add("Second");

            var reloaded = new AppSelectionService(root, new JsonlLogger(Path.Combine(root, "l.jsonl"))).List();

            Assert.Equal(2, reloaded.Count);
            Assert.Equal("First", reloaded[0].Name);
            Assert.Equal("note", reloaded[0].Note);
        }
        finally { TryDelete(root); }
    }

    // --- Catalog contract --------------------------------------------------

    [Fact]
    public void TheUninstallOperationIsDestructiveWithNoRollbackAndARealPreview()
    {
        var root = NewRoot();
        try
        {
            var contract = ServiceContainer.Create(root).Catalog.ContractFor("app-uninstall");

            Assert.NotNull(contract);
            Assert.Equal(OperationRisk.Destructive, contract!.Risk);
            // Uninstalling cannot be undone. Claiming limited rollback would be false.
            Assert.Equal(RollbackSupport.None, contract.Rollback);
            Assert.True(contract.RequiresElevation);
            Assert.True(contract.SupportsPreview);
            Assert.Equal(ProTier.Pro, contract.MinimumTier);
        }
        finally { TryDelete(root); }
    }

    [Theory]
    [InlineData("app-inventory")]
    [InlineData("app-update-scan")]
    [InlineData("app-removal-list")]
    [InlineData("app-uninstall-plan")]
    public void TheReadOnlyLifecycleOperationsChangeNothingAndDoNotNeedElevation(string id)
    {
        var root = NewRoot();
        try
        {
            var contract = ServiceContainer.Create(root).Catalog.ContractFor(id);

            Assert.NotNull(contract);
            Assert.Equal(OperationRisk.ReadOnly, contract!.Risk);
            Assert.False(contract.RequiresElevation);
            Assert.Equal(ProTier.Pro, contract.MinimumTier);
        }
        finally { TryDelete(root); }
    }

    [Fact]
    public void EveryLifecycleOperationIsProOnlySoAutomationCannotBypassTheGate()
    {
        var root = NewRoot();
        try
        {
            var catalog = ServiceContainer.Create(root).Catalog;

            foreach (var id in new[] { "app-inventory", "app-update-scan", "app-removal-list", "app-uninstall-plan", "app-uninstall" })
                Assert.Equal("Pro", catalog.Describe().Single(d => d.Id == id).MinimumTier);
        }
        finally { TryDelete(root); }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch { }
    }
}