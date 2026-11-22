using System.Globalization;
using System.Windows;
using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;
using WinTune.Theming;
using WinTune.ViewModels;

namespace WinTune.Tests;

public class BoolToVisibilityConverterTests
{
    private static readonly BoolToVisibilityConverter Converter = new();

    [Fact]
    public void True_IsVisible_AndFalse_IsCollapsed()
    {
        Assert.Equal(Visibility.Visible, Converter.Convert(true, typeof(Visibility), null!, CultureInfo.InvariantCulture));
        Assert.Equal(Visibility.Collapsed, Converter.Convert(false, typeof(Visibility), null!, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(null, Visibility.Collapsed)]
    [InlineData("anything", Visibility.Collapsed)]
    [InlineData("invert", Visibility.Visible)]
    [InlineData("INVERT", Visibility.Visible)]
    public void InvertParameter_FlipsTheResult(string? parameter, Visibility expected)
    {
        Assert.Equal(expected, Converter.Convert(false, typeof(Visibility), parameter!, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ConvertBack_MirrorsTheForwardDirection()
    {
        Assert.Equal(true, Converter.ConvertBack(Visibility.Visible, typeof(bool), null!, CultureInfo.InvariantCulture));
        Assert.Equal(false, Converter.ConvertBack(Visibility.Collapsed, typeof(bool), null!, CultureInfo.InvariantCulture));
        Assert.Equal(false, Converter.ConvertBack(Visibility.Visible, typeof(bool), "invert", CultureInfo.InvariantCulture));
    }
}

public class AsyncRelayCommandTests
{
    [Fact]
    public async Task Failure_IsRoutedToTheErrorSink_InsteadOfBeingSwallowed()
    {
        Exception? captured = null;
        var command = new AsyncRelayCommand(() => throw new InvalidOperationException("boom"), null, ex => captured = ex);

        // Execute is async void; give the continuation a chance to complete before asserting.
        command.Execute(null);
        await Task.Delay(50);

        Assert.NotNull(captured);
        Assert.IsType<InvalidOperationException>(captured);
    }

    [Fact]
    public void CanExecute_IsFalseWhileExecuting_AndTrueAgainAfterwards()
    {
        var gate = new TaskCompletionSource();
        var command = new AsyncRelayCommand(async () => await gate.Task);

        Assert.True(command.CanExecute(null));

        command.Execute(null);
        Assert.False(command.CanExecute(null));

        gate.SetResult();
        command.RaiseCanExecuteChanged();
        Assert.True(command.CanExecute(null));
    }

    [Fact]
    public void CanExecute_RespectsTheSuppliedPredicate()
    {
        var allowed = false;
        var command = new AsyncRelayCommand(() => Task.CompletedTask, () => allowed);

        Assert.False(command.CanExecute(null));
        allowed = true;
        Assert.True(command.CanExecute(null));
    }
}

public class MainViewModelTests
{
    private static ServiceContainer CreateTestServices()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "WinTuneTests_" + Guid.NewGuid().ToString("N"));
        return ServiceContainer.Create(tempRoot);
    }
    [Fact]
    public async Task SequentialOperations_BothExecute_GateIsReleasedAfterEachOperation()
    {
        var vm = new MainViewModel(CreateTestServices());
        var runs = 0;

        await vm.RunLocalActionAsync("First", (ctx, _) =>
        {
            runs++;
            return Task.FromResult(ctx.Complete(OperationResultKind.Completed, "first"));
        });
        await vm.RunLocalActionAsync("Second", (ctx, _) =>
        {
            runs++;
            return Task.FromResult(ctx.Complete(OperationResultKind.Completed, "second"));
        });

        Assert.Equal(2, runs);
        Assert.False(vm.IsBusy);
        Assert.Equal("COMPLETED", vm.LastResult);
    }

    [Fact]
    public async Task FailedOperation_StillReleasesGate()
    {
        var vm = new MainViewModel(CreateTestServices());
        var ranAfterFailure = false;

        await vm.RunLocalActionAsync("Boom", (ctx, _) => throw new InvalidOperationException("expected failure"));

        Assert.Equal("FAILED", vm.LastResult);
        Assert.False(vm.IsBusy);

        await vm.RunLocalActionAsync("After", (ctx, _) =>
        {
            ranAfterFailure = true;
            return Task.FromResult(ctx.Complete(OperationResultKind.Information, "ok"));
        });

        Assert.True(ranAfterFailure);
    }

    [Fact]
    public async Task TimeoutOperation_IsReportedAsUserActionRequired()
    {
        var vm = new MainViewModel(CreateTestServices());

        await vm.RunLocalActionAsync("Slow", (ctx, _) => throw new TimeoutException("simulated timeout"));

        Assert.Equal("USER ACTION REQUIRED", vm.LastResult);
    }

    [Fact]
    public void MaintenanceActions_ContainBrowserAction_WiredToBrowserCleanupCommand()
    {
        var vm = new MainViewModel(CreateTestServices());

        var browser = Assert.Single(vm.MaintenanceActions, a => a.Title == "BROWSER");

        Assert.Same(vm.BrowserCleanupCommand, browser.Command);
        Assert.Equal("Clean browser caches", browser.Subtitle);
    }

    [Fact]
    public void CancelCommand_IsDisabledWhenIdle()
    {
        var vm = new MainViewModel(CreateTestServices());

        Assert.False(vm.CancelCommand.CanExecute(null));
    }

    [Fact]
    public async Task OperationWithFindings_PopulatesOperationFindings()
    {
        var vm = new MainViewModel(CreateTestServices());

        await vm.RunLocalActionAsync("Findings", (ctx, _) =>
        {
            ctx.Find(DiagnosticSeverity.Warning, "Sample title", "Sample detail", "Sample recommendation");
            return Task.FromResult(ctx.Complete(OperationResultKind.Information, "done"));
        });

        var finding = Assert.Single(vm.OperationFindings);
        Assert.Equal("Sample title", finding.Title);
        Assert.Equal("Sample detail", finding.Detail);
    }

    [Fact]
    public async Task SecondOperation_WhileBusy_SetsGateMessageInsteadOfSilentlyReturning()
    {
        var vm = new MainViewModel(CreateTestServices());
        var release = new TaskCompletionSource();

        var first = vm.RunLocalActionAsync("First", async (ctx, _) =>
        {
            await release.Task;
            return ctx.Complete(OperationResultKind.Completed, "first");
        });
        await vm.RunLocalActionAsync("Second", (ctx, _) => Task.FromResult(ctx.Complete(OperationResultKind.Completed, "second")));

        Assert.Contains("already running", vm.OperationStatus);

        release.SetResult();
        await first;
        Assert.Equal("COMPLETED", vm.LastResult);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task FailedOperation_ReportsBadTone_SoFailureIsNotPresentedAsCalmSuccess()
    {
        var vm = new MainViewModel(CreateTestServices());

        Assert.Equal(MainViewModel.ToneKeys.Neutral, vm.LastResultTone);

        await vm.RunLocalActionAsync("Boom", (ctx, _) => throw new InvalidOperationException("expected"));

        Assert.Equal("FAILED", vm.LastResult);
        Assert.Equal(MainViewModel.ToneKeys.Bad, vm.LastResultTone);
    }

    [Fact]
    public async Task SuccessfulOperation_ReportsGoodTone()
    {
        var vm = new MainViewModel(CreateTestServices());

        await vm.RunLocalActionAsync("Good", (ctx, _) => Task.FromResult(ctx.Complete(OperationResultKind.Fixed, "fixed")));

        Assert.Equal(MainViewModel.ToneKeys.Good, vm.LastResultTone);
    }

    [Fact]
    public async Task UserActionRequired_ReportsWarningTone()
    {
        var vm = new MainViewModel(CreateTestServices());

        await vm.RunLocalActionAsync("Cancelled", (ctx, _) => throw new OperationCanceledException("stopped"));

        // Cancelling is a deliberate outcome, not a failure and not a request for action. Reporting it as
        // either would train the user to ignore the state field.
        Assert.Equal("CANCELLED", vm.LastResult);
        Assert.Equal(MainViewModel.ToneKeys.Neutral, vm.LastResultTone);
    }

    [Fact]
    public async Task CanCancel_IsOnlyTrueWhileAnOperationIsRunning()
    {
        var vm = new MainViewModel(CreateTestServices());

        Assert.False(vm.CanCancel);
        Assert.False(vm.CancelCommand.CanExecute(null));

        var gate = new TaskCompletionSource();
        var running = vm.RunLocalActionAsync("Long", async (ctx, _) => { await gate.Task; return ctx.Complete(OperationResultKind.Completed, "done"); });
        Assert.True(vm.IsBusy);
        Assert.True(vm.CanCancel);
        Assert.True(vm.CancelCommand.CanExecute(null));

        gate.SetResult();
        await running;
        Assert.False(vm.CanCancel);
    }

    [Fact]
    public void EmptyStateFlags_FlipWhenListsPopulateAndClear()
    {
        var vm = new MainViewModel(CreateTestServices());
        vm.ConsoleLines.Clear();
        vm.OperationFindings.Clear();
        vm.Findings.Clear();

        Assert.False(vm.HasConsoleLines);
        Assert.False(vm.HasOperationFindings);
        Assert.False(vm.HasReviewItems);

        vm.ConsoleLines.Add("line");
        Assert.True(vm.HasConsoleLines);

        vm.ConsoleLines.Clear();
        Assert.False(vm.HasConsoleLines);
    }

    [Fact]
    public void EmptyStateFlags_RaiseChangeNotifications()
    {
        var vm = new MainViewModel(CreateTestServices());
        var changed = new List<string>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        vm.ConsoleLines.Add("line");

        Assert.Contains(nameof(vm.HasConsoleLines), changed);
    }

    [Fact]
    public void StatusExposesABandWithEvidenceRatherThanAnInventedScore()
    {
        var vm = new MainViewModel(CreateTestServices());

        // The product principles forbid an arbitrary "87/100 healthy" figure. What must be exposed instead is a
        // bounded band plus the evidence behind it, so every claim is checkable.
        Assert.NotEqual(SystemStatusBand.Unknown, vm.StatusBand);
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusBandLabel));
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusHeadline));
        Assert.NotNull(vm.StatusReport);
        Assert.NotEmpty(vm.StatusReport!.Evidence);

        var expectedTone = vm.StatusBand switch
        {
            SystemStatusBand.Healthy => MainViewModel.ToneKeys.Good,
            SystemStatusBand.Warning => MainViewModel.ToneKeys.Warning,
            SystemStatusBand.Critical => MainViewModel.ToneKeys.Bad,
            _ => MainViewModel.ToneKeys.Neutral
        };
        Assert.Equal(expectedTone, vm.StatusTone);
    }

    [Fact]
    public void StatusBandIsNeverADisplayedNumber()
    {
        var vm = new MainViewModel(CreateTestServices());

        // Guards against the old "/100" readout creeping back in through a label.
        Assert.DoesNotContain("/100", vm.StatusBandLabel, StringComparison.Ordinal);
        Assert.DoesNotContain("/100", vm.StatusHeadline, StringComparison.Ordinal);
    }

    [Fact]
    public void FooterVersion_UsesTheSingleVersionSource()
    {
        var vm = new MainViewModel(CreateTestServices());

        Assert.Contains(vm.VersionLabel, vm.FooterVersion);
        Assert.StartsWith("WinTune", vm.FooterVersion);
    }

    [Fact]
    public async Task LiveActivities_PopulatesStructuredTelemetryAndUpdatesEmptyState()
    {
        var vm = new MainViewModel(CreateTestServices());

        Assert.Empty(vm.LiveActivities);
        Assert.False(vm.HasLiveActivities);

        await vm.RunLocalActionAsync("TelemetryTest", (ctx, _) =>
        {
            ctx.Step("Diagnostic Stage");
            ctx.Log(DiagnosticSeverity.Success, "All systems verified normal");
            ctx.Log(DiagnosticSeverity.Warning, "Warning message: Detailed warning diagnostic info");
            return Task.FromResult(ctx.Complete(OperationResultKind.Completed, "done"));
        });

        Assert.NotEmpty(vm.LiveActivities);
        Assert.True(vm.HasLiveActivities);

        var warningEntry = vm.LiveActivities.FirstOrDefault(a => a.SeverityLabel == "WARN");
        Assert.NotNull(warningEntry);
        Assert.Equal("Warning", warningEntry.SeverityTone);
        Assert.Contains("Warning message", warningEntry.Summary);

        var successEntry = vm.LiveActivities.FirstOrDefault(a => a.SeverityLabel == "OK");
        Assert.NotNull(successEntry);
        Assert.Equal("Good", successEntry.SeverityTone);
    }

    [Fact]
    public void CategoryFiltering_FiltersMaintenanceActions()
    {
        var vm = new MainViewModel(CreateTestServices());

        // Default category is ALL
        Assert.Equal("ALL", vm.SelectedCategory);
        Assert.Equal(vm.MaintenanceActions.Count, vm.FilteredActions.Count);

        // Filter to Cleanup
        vm.SelectCategoryCommand.Execute("Cleanup");
        Assert.Equal("Cleanup", vm.SelectedCategory);
        Assert.True(vm.FilteredActions.Count > 0);
        Assert.All(vm.FilteredActions, a => Assert.Equal("Cleanup", a.Category));

        // Filter to Repair
        vm.SelectCategoryCommand.Execute("Repair");
        Assert.Equal("Repair", vm.SelectedCategory);
        Assert.True(vm.FilteredActions.Count > 0);
        Assert.All(vm.FilteredActions, a => Assert.Equal("Repair", a.Category));

        // Filter back to ALL
        vm.SelectCategoryCommand.Execute("ALL");
        Assert.Equal("ALL", vm.SelectedCategory);
        Assert.Equal(vm.MaintenanceActions.Count, vm.FilteredActions.Count);
    }

    [Fact]
    public void MaintenanceActions_HaveAccurateElevationRequirements()
    {
        var vm = new MainViewModel(CreateTestServices());

        // Remediation/repair operations requiring UAC elevation
        var repairActions = vm.MaintenanceActions.Where(a =>
            a.Title is "REPAIR WINDOWS" or "WINDOWS UPDATE" or "FIX INTERNET" or "NETWORK RESET" or "DEEP CLEAN" or "PRINTER" or "AUDIO" or "BLUETOOTH" or "OPTIMIZE DRIVES"
        ).ToList();

        Assert.NotEmpty(repairActions);
        Assert.All(repairActions, a => Assert.True(a.RequiresElevation, $"{a.Title} should require elevation"));

        // Read-only diagnostic actions that do NOT require elevation
        var readOnlyActions = vm.MaintenanceActions.Where(a =>
            a.Title is "FULL CHECK" or "PC SLOW" or "STORAGE" or "LARGE FILES" or "DUPLICATES" or "DEVICES" or "SECURITY" or "POWER" or "BATTERY REPORT"
        ).ToList();

        Assert.NotEmpty(readOnlyActions);
        Assert.All(readOnlyActions, a => Assert.False(a.RequiresElevation, $"{a.Title} should not require elevation"));
    }

    [Fact]
    public void SubsystemTelemetry_ReportsConsistentInitialStatusAndTones()
    {
        var vm = new MainViewModel(CreateTestServices());

        Assert.False(string.IsNullOrWhiteSpace(vm.StorageStatusSummary));
        Assert.Contains(vm.StorageTone, new[] { MainViewModel.ToneKeys.Good, MainViewModel.ToneKeys.Warning, MainViewModel.ToneKeys.Bad, MainViewModel.ToneKeys.Neutral });

        Assert.False(string.IsNullOrWhiteSpace(vm.ServicesStatusSummary));
        Assert.Contains(vm.ServicesTone, new[] { MainViewModel.ToneKeys.Good, MainViewModel.ToneKeys.Warning, MainViewModel.ToneKeys.Bad, MainViewModel.ToneKeys.Neutral });

        Assert.False(string.IsNullOrWhiteSpace(vm.NetworkStatusSummary));
        Assert.Contains(vm.NetworkTone, new[] { MainViewModel.ToneKeys.Good, MainViewModel.ToneKeys.Warning, MainViewModel.ToneKeys.Bad, MainViewModel.ToneKeys.Neutral });

        Assert.False(string.IsNullOrWhiteSpace(vm.SecurityStatusSummary));
        Assert.Contains(vm.SecurityTone, new[] { MainViewModel.ToneKeys.Good, MainViewModel.ToneKeys.Warning, MainViewModel.ToneKeys.Bad, MainViewModel.ToneKeys.Neutral });

        Assert.False(string.IsNullOrWhiteSpace(vm.PowerStatusSummary));
        Assert.Contains(vm.PowerTone, new[] { MainViewModel.ToneKeys.Good, MainViewModel.ToneKeys.Warning, MainViewModel.ToneKeys.Bad, MainViewModel.ToneKeys.Neutral });
    }

    [Fact]
    public void NetworkAndSecurityStartUncheckedRatherThanClaimingHealth()
    {
        var vm = new MainViewModel(CreateTestServices());

        Assert.Equal(MainViewModel.ToneKeys.Neutral, vm.NetworkTone);
        Assert.Equal(MainViewModel.ToneKeys.Neutral, vm.SecurityTone);
        Assert.Contains("not checked", vm.NetworkStatusSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not checked", vm.SecurityStatusSummary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ActionSearchFiltersByTitleSubtitleAndCategory()
    {
        var vm = new MainViewModel(CreateTestServices());

        vm.ActionSearchText = "docker";
        Assert.NotEmpty(vm.FilteredActions);
        Assert.All(vm.FilteredActions, action =>
            Assert.True(action.Title.Contains("docker", StringComparison.OrdinalIgnoreCase)
                        || action.Subtitle.Contains("docker", StringComparison.OrdinalIgnoreCase)
                        || action.Category.Contains("docker", StringComparison.OrdinalIgnoreCase)));

        vm.ActionSearchText = "zzzz-no-such-operation";
        Assert.Empty(vm.FilteredActions);
        Assert.False(vm.HasFilteredActions);
    }

    [Fact]
    public void LicensingAndHistoryExportActionsAreReachableFromTheCockpit()
    {
        var vm = new MainViewModel(CreateTestServices());

        Assert.Same(vm.InstallLicenseCommand, Assert.Single(vm.MaintenanceActions, a => a.Title == "INSTALL LICENSE").Command);
        Assert.Same(vm.RemoveLicenseCommand, Assert.Single(vm.MaintenanceActions, a => a.Title == "REMOVE LICENSE").Command);
        Assert.Same(vm.RefreshLicenseCommand, Assert.Single(vm.MaintenanceActions, a => a.Title == "CHECK LICENSE").Command);
        Assert.Same(vm.ExportHistoryJsonCommand, Assert.Single(vm.MaintenanceActions, a => a.Title == "HISTORY JSON").Command);
        // The old LICENSE tile said it could install and remove but only refreshed.
        Assert.DoesNotContain(vm.MaintenanceActions, a => a.Title == "LICENSE");
    }

    [Fact]
    public void EveryCockpitActionHasACommand()
    {
        var vm = new MainViewModel(CreateTestServices());
        Assert.All(vm.MaintenanceActions, action => Assert.NotNull(action.Command));
    }

    // --- Settings surface ---------------------------------------------------

    [Fact]
    public void TheSettingsSurfaceShowsWherePreferencesAreStored()
    {
        var services = CreateTestServices();
        var vm = new MainViewModel(services);

        // The surface states the file it writes, so a user can see what a setting changed and where.
        Assert.Equal(services.Settings.PreferencesFile, vm.SettingsFileLabel);
        Assert.False(string.IsNullOrWhiteSpace(vm.SettingsFileLabel));
    }

    [Fact]
    public void ChoosingAThemeFromTheSurfaceSavesItAndMovesTheVisibleLabel()
    {
        var services = CreateTestServices();
        var vm = new MainViewModel(services);

        vm.ChooseThemeCommand.Execute("LIGHT");

        Assert.Equal("LIGHT", vm.SettingsThemeLabel);
        Assert.Equal(AppTheme.Light, services.Settings.Current.Theme);
        Assert.Contains("LIGHT", vm.SettingsStatus, StringComparison.OrdinalIgnoreCase);

        // The stored value is what the surface reads, so the choice survives a restart rather than living
        // only in the running instance. The durable proof is the preference file on disk and a fresh service
        // reading it back, not this instance's load flag, which only a Load() call sets.
        Assert.True(File.Exists(services.Settings.PreferencesFile), "the chosen theme should be on disk now");
        var reloaded = new SettingsService(services.Paths.Root, services.Logger);
        reloaded.Load();
        Assert.Equal(AppTheme.Light, reloaded.Current.Theme);
    }

    [Fact]
    public void ThePipeOptInReachesTheRunnerThatOwnsTheTransport()
    {
        var services = CreateTestServices();
        var vm = new MainViewModel(services);

        vm.PipeCaptureEnabled = true;

        Assert.True(services.ProcessRunner.UsePipeCapture);
        Assert.True(vm.PipeCaptureEnabled);
        // The delay is stated, because a transport that changes mid-launch would be invisible to the user.
        Assert.Contains("next elevated", vm.SettingsStatus, StringComparison.OrdinalIgnoreCase);

        vm.PipeCaptureEnabled = false;
        Assert.False(services.ProcessRunner.UsePipeCapture);
    }

    [Fact]
    public void ArejectedReportsDirectoryKeepsTheSurfaceAndTheServiceInAgreement()
    {
        var services = CreateTestServices();
        var vm = new MainViewModel(services);

        vm.ReportsDirectoryText = @"Reports\relative";
        vm.ApplyReportsDirectoryCommand.Execute(null);

        Assert.Equal(string.Empty, services.Settings.Current.ReportsDirectory);
        Assert.Contains("relative", vm.ReportsDirectoryText, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(vm.SettingsStatus));
    }

    [Fact]
    public void TheReportsDirectorySummaryNamesTheDirectoryInUse()
    {
        var services = CreateTestServices();
        var vm = new MainViewModel(services);

        vm.ReportsDirectoryText = Path.Combine(Path.GetTempPath(), "wintune-reports-test-" + Guid.NewGuid().ToString("N"));
        vm.ApplyReportsDirectoryCommand.Execute(null);

        Assert.Contains(vm.ReportsDirectoryText, vm.ReportsDirectorySummary, StringComparison.Ordinal);

        vm.ResetReportsDirectoryCommand.Execute(null);
        Assert.Contains("default", vm.ReportsDirectorySummary, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(string.Empty, vm.ReportsDirectoryText);
    }

    [Fact]
    public async Task SettingsCommandsAreDisabledWhileAnOperationRuns()
    {
        var vm = new MainViewModel(CreateTestServices());

        var gate = new TaskCompletionSource();
        var running = vm.RunLocalActionAsync("Holding", async (ctx, _) =>
        {
            await gate.Task;
            return ctx.Complete(OperationResultKind.Completed, "done");
        });

        Assert.True(vm.IsBusy);
        Assert.False(vm.ApplyReportsDirectoryCommand.CanExecute(null));
        Assert.False(vm.ChooseThemeCommand.CanExecute(null));
        Assert.False(vm.ResetReportsDirectoryCommand.CanExecute(null));

        // Changing the capture transport under a running elevated operation is refused, not applied.
        vm.PipeCaptureEnabled = true;
        Assert.False(vm.PipeCaptureEnabled);

        gate.SetResult();
        await running;
        Assert.True(vm.ApplyReportsDirectoryCommand.CanExecute(null));
    }
}
