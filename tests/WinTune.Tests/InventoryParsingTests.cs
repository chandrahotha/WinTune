using WinTune.Infrastructure;
using WinTune.Models;
using WinTune.Services;

namespace WinTune.Tests;

/// <summary>
/// Security posture, scheduled task and service inventory parsing.
/// </summary>
/// <remarks>
/// The recurring theme is refusing to overstate. A control that could not be read is not reported as healthy; a
/// Windows machine with a wall of stopped services is normal, so the useful subset is called out instead; and a
/// service that is set to start automatically but is not running is a different problem from one that is
/// deliberately set to manual.
/// </remarks>
public sealed class InventoryParsingTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"wintune-inv-{Guid.NewGuid():N}");

    // --- Security posture ---------------------------------------------------

    [Theory]
    [InlineData(0, true)]    // prompts disabled entirely: every elevation is auto-approved
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    public void UacAtZeroAutoApprovesEveryElevationRequest(int value, bool autoApproves)
    {
        // 0 is the value people set to stop the popups, and it removes the boundary the permission model rests on.
        Assert.Equal(autoApproves, SecurityPostureService.UacAutoApproves(value));
    }

    [Fact]
    public void UacIsReportedAsNeedingAttentionOnlyWhenItActuallyAutoApproves()
    {
        var off = ReportWithUac(0);
        var prompting = ReportWithUac(2);
        var unreadable = ReportWithUac(-1);

        Assert.False(off.UacAlwaysNotifies);
        Assert.True(prompting.UacAlwaysNotifies);
        // An unreadable value must not be reported as a disabled prompt: that would be a claim nobody checked.
        Assert.True(unreadable.UacUnreadable);
        Assert.False(unreadable.UacAlwaysNotifies);
    }

    private static SecurityPostureReport ReportWithUac(int value) =>
        new([], [], [], value, false, 0);

    [Fact]
    public void AnUnreadableUacValueIsNotCountedAsASecurityFailure()
    {
        var report = ReportWithUac(-1);

        Assert.Contains("could not be read", report.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("does not prompt", report.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DisabledControlsAreReportedAsExposuresAndHealthyOnesAreNot()
    {
        var report = new SecurityPostureReport(
        [
            new("BitLocker", "Off", false, "not encrypted", "Turn it on"),
            new("Secure Boot", "On", true, "enforced", null!)
        ], [], [], 2, false, 0);

        Assert.Single(report.Exposures);
        Assert.Single(report.Healthy);
        Assert.Equal("BitLocker", report.Exposures[0].Name);
    }

    [Fact]
    public void AdministratorCountIsReportedAsAFactNotAsAFinding()
    {
        var report = new SecurityPostureReport(
            [],
            [new("Administrator", true, true, null, null, null), new("user2", true, true, null, null, null)],
            [], 2, false, 0);

        // The count is a fact about the machine. Whether two administrators is too many is the owner's call.
        Assert.Equal(2, report.AdministratorCount);
    }

    [Fact]
    public void DomainPrincipalsAreNotCountedAsLocalAdministrators()
    {
        // A domain identity in the local Administrators group is a real finding, but calling it a local account
        // would be a different claim and would misstate where the access comes from.
        var json = """
        [
          {"Name":"DESKTOP\\Administrator","PrincipalSource":"Local","SID":"S-1-5-21-1-500"},
          {"Name":"CONTOSO\\domainadmin","PrincipalSource":"Domain","SID":"S-1-5-21-2-1104"},
          {"Name":"DESKTOP\\user2","PrincipalSource":"Local","SID":"S-1-5-21-1-1001"}
        ]
        """;

        var accounts = SecurityPostureService.ParseLocalAccounts(json);

        Assert.Equal(2, accounts.Count);
        Assert.DoesNotContain(accounts, a => a.Name == "domainadmin");
    }

    [Fact]
    public void LocalAccountNamesAreStrippedOfTheirMachinePrefix()
    {
        var json = """[{"Name":"DESKTOP-WS\\Administrator","PrincipalSource":"Local","SID":"S-1-5-21-1-500"}]""";

        var account = SecurityPostureService.ParseLocalAccounts(json).Single();

        Assert.Equal("Administrator", account.Name);
    }

    [Fact]
    public void MalformedAccountOutputYieldsNoAccountsRatherThanThrowing()
    {
        Assert.Empty(SecurityPostureService.ParseLocalAccounts("not json"));
        Assert.Empty(SecurityPostureService.ParseLocalAccounts(""));
    }

    [Fact]
    public void PostureFindingTextNeverClaimsAReadFailureIsHealthy()
    {
        var report = new SecurityPostureReport(
            [new("TPM", "Unknown", false, "WinTune could not read the TPM state. This is not the same as the control being off.", "Check it in Windows Security.")],
            [], [], 2, false, 0);

        var exposure = Assert.Single(report.Exposures);
        Assert.Contains("not the same as", exposure.Detail, StringComparison.OrdinalIgnoreCase);
    }

    // --- Scheduled tasks ---------------------------------------------------

    /// <summary>Builds one encoded row the way the PowerShell query does.</summary>
    private static string Row(params string?[] fields) =>
        string.Join('\t', fields.Select(f => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(f ?? string.Empty))));

    [Fact]
    public void ATaskRowIsParsed()
    {
        var output = Row("\\Microsoft\\Windows\\", "Defrag", "Ready", "Microsoft", "Background optimisation", "MSFT_TaskTrigger", "0", "2026-07-01T02:00:00Z", "2026-07-08T02:00:00Z");

        var task = SystemInventoryService.ParseScheduledTasks(output).Single();

        Assert.Equal("Defrag", task.TaskName);
        Assert.Equal("Ready", task.State);
        Assert.Equal("Microsoft", task.Author);
        Assert.Equal(0, task.LastResult);
        // Field 7 is the last run and field 8 the next; a swap here would report every task as having run in
        // the future, which is the kind of error a user would act on.
        Assert.Equal(1, task.LastRun?.Day);
        Assert.Equal(8, task.NextRun?.Day);
    }

    [Fact]
    public void ADescriptionContainingQuotesSurvivesTheRoundTrip()
    {
        // The defect this guards. Windows PowerShell 5.1's ConvertTo-Json drops the backslashes that escape a
        // quote once the payload passes a few tens of kilobytes, so a task description containing one produced
        // invalid JSON and the whole inventory parsed to nothing. The Base64 table format has no escaping to
        // get wrong, and this is the exact string that triggered it on a real machine.
        const string description = "The Default Browser Agent \"BackgroundAppUpdate\" setting";
        var output = Row("\\Mozilla\\", "Firefox Default Browser Agent", "Ready", "Mozilla", description, "MSFT_TaskTimeTrigger", "0", "", "");

        var task = SystemInventoryService.ParseScheduledTasks(output).Single();

        Assert.Equal(description, task.Description);
    }

    [Fact]
    public void ADescriptionContainingTabsAndNewlinesSurvivesTheRoundTrip()
    {
        const string description = "line one\nline\ttwo — with a dash";
        var output = Row("\\", "T", "Ready", null, description, null, "0", "", "");

        var task = SystemInventoryService.ParseScheduledTasks(output).Single();

        Assert.Equal(description, task.Description);
        // The row must still be one row: an embedded newline would otherwise split it into two records.
        Assert.Single(SystemInventoryService.ParseScheduledTasks(output));
    }

    [Fact]
    public void ABlankRunTimeMeansTheTaskHasNeverRun()
    {
        var output = Row("\\", "Never", "Ready", null, null, null, "0", "", "");

        Assert.Null(SystemInventoryService.ParseScheduledTasks(output).Single().LastRun);
        Assert.Null(SystemInventoryService.ParseScheduledTasks(output).Single().NextRun);
    }

    [Fact]
    public void MultipleRowsAreParsed()
    {
        var output = string.Join('\n',
            Row("\\", "A", "Ready", null, null, null, "0", "", ""),
            Row("\\", "B", "Disabled", null, null, null, "1", "2026-07-01T00:00:00Z", ""));

        Assert.Equal(2, SystemInventoryService.ParseScheduledTasks(output).Count);
    }

    [Fact]
    public void CarriageReturnsFromWindowsLineEndingsDoNotCorruptTheLastField()
    {
        // PowerShell terminates lines with CRLF and the separator is LF. A CR left inside the final Base64 field
        // would corrupt the last column of every row.
        var output = Row("\\", "A", "Ready", null, null, null, "0", "", "") + "\r\n"
                   + Row("\\", "B", "Ready", null, null, null, "0", "", "") + "\r\n";

        var tasks = SystemInventoryService.ParseScheduledTasks(output);

        Assert.Equal(2, tasks.Count);
        Assert.Equal("0", tasks[0].LastResult.ToString());
    }

    [Fact]
    public void AnEmptyQueryYieldsNoTasksRatherThanThrowing()
    {
        Assert.Empty(SystemInventoryService.ParseScheduledTasks(""));
        Assert.Empty(SystemInventoryService.ParseScheduledTasks(null));
    }

    [Fact]
    public void ARowWithNoNameIsSkipped()
    {
        Assert.Empty(SystemInventoryService.ParseScheduledTasks(Row("\\", "", "Ready", null, null, null, "0", "", "")));
    }

    [Fact]
    public void TaskFullNameIsReconstructedFromPathAndName()
    {
        var output = Row("\\Acme\\Updater\\", "DailyCheck", "Ready", null, null, null, "0", "", "");

        var task = SystemInventoryService.ParseScheduledTasks(output).Single();

        Assert.Equal("Acme\\Updater\\DailyCheck", task.FullName);
        Assert.Equal("Acme/Updater", task.Folder);
    }

    [Theory]
    [InlineData(0, false)]        // succeeded
    [InlineData(267009, false)]   // 0x41301: still running when last checked, not a failure
    [InlineData(1, true)]         // incorrect function
    [InlineData(2, true)]         // file not found
    [InlineData(5, true)]         // access denied
    [InlineData(1234, true)]      // a generic non-zero task exit code
    public void ATaskFailureIsDistinguishedFromATaskStillRunning(int lastResult, bool failed)
    {
        // 0x41301 is the code for "the task was running when it was inspected". Reporting it as a failure sends
        // the user chasing a long job that is working exactly as intended.
        var output = Row("\\", "T", "Running", null, null, null, lastResult.ToString(), "", "");

        var task = SystemInventoryService.ParseScheduledTasks(output).Single();

        Assert.Equal(failed, task.LastRunFailed);
    }

    [Fact]
    public void MicrosoftTasksAreDistinguishedFromThirdPartyOnes()
    {
        var output = string.Join('\n',
            Row("\\Microsoft\\Windows\\", "Defrag", "Ready", null, null, null, "0", "", ""),
            Row("\\Acme\\", "Update", "Ready", null, null, null, "1", "", ""));

        var tasks = SystemInventoryService.ParseScheduledTasks(output);

        Assert.True(tasks.Single(t => t.TaskName == "Defrag").IsMicrosoftTask);
        Assert.False(tasks.Single(t => t.TaskName == "Update").IsMicrosoftTask);
    }

    [Fact]
    public void ADisabledTaskIsReportedAsDisabledRatherThanHealthy()
    {
        var output = Row("\\Acme\\", "Old", "Disabled", null, null, null, "0", "", "");

        var task = SystemInventoryService.ParseScheduledTasks(output).Single();

        Assert.False(task.IsEnabled);
    }

    [Fact]
    public void TheStillRunningTaskCodeIsTheOneTaskSchedulerActuallyUses()
    {
        // 0x41301, not the 267011 that appears in some third-party write-ups. Getting this wrong means a
        // long-running task is reported as a failure every time it is inspected while working.
        Assert.Equal(0x41301, SystemInventoryService.TaskStillRunning);
    }

    [Fact]
    public void TaskInventoryWithNoFailuresSaysSoPlainly()
    {
        var report = new ScheduledTaskReport(
        [
            new("\\", "A", "Ready", null, null, null, null, null, 0, null)
        ], [], 1, 0, 0, 1);

        Assert.False(report.HasFailures);
        Assert.Contains("None reported a failed last run", report.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyTaskInventoryDoesNotClaimHealth()
    {
        var report = new ScheduledTaskReport([], [], 0, 0, 0, 0);

        // "No tasks" and "no problems" are different claims, and the second would be false.
        Assert.Equal("No scheduled tasks were returned.", report.Summary);
    }

    [Fact]
    public void GarbageTaskOutputYieldsAnEmptyInventory()
    {
        Assert.Empty(SystemInventoryService.ParseScheduledTasks("\r\n\r\n"));
    }

    // --- Services ----------------------------------------------------------

    [Fact]
    public void AServiceSetToAutomaticButNotRunningIsCalledOut()
    {
        var output = string.Join('\n',
            Row("AcmeSvc", "Acme Service", "Stopped", "Auto", null),
            Row("Spooler", "Print Spooler", "Running", "Auto", null),
            Row("Themes", "Themes", "Stopped", "Manual", null));

        var services = SystemInventoryService.ParseServices(output);
        var stoppedAutomatic = services.Where(s => s.IsAutomatic && !s.IsRunning).ToList();

        // This is the group that actually explains a dependency failing. A wall of stopped services is normal.
        Assert.Single(stoppedAutomatic);
        Assert.Equal("AcmeSvc", stoppedAutomatic[0].Name);
        Assert.True(services.Single(s => s.Name == "Themes").IsManual);
    }

    [Fact]
    public void AServiceStartModeOfAutoIsRecognisedAsAutomatic()
    {
        // Win32_Service reports "Auto". Matching only "Automatic" would make every real automatic service look
        // manual and the stopped-automatic finding would never fire on a real machine.
        var service = SystemInventoryService.ParseServices(Row("AcmeSvc", "Acme", "Stopped", "Auto", null)).Single();

        Assert.True(service.IsAutomatic);
    }

    [Fact]
    public void AServiceDescriptionWithQuotesIsNotSwallowed()
    {
        const string description = "Handles \"the thing\" properly";
        var service = SystemInventoryService.ParseServices(Row("X", "X", "Running", "Auto", description)).Single();

        Assert.Equal(description, service.Description);
    }

    [Fact]
    public void ADeliberatelyManualServiceIsNotReportedAsAnAutomaticFailure()
    {
        var service = SystemInventoryService.ParseServices(Row("Foo", "Foo", "Stopped", "Manual", null)).Single();

        Assert.False(service.IsAutomatic);
        Assert.True(service.IsManual);
    }

    [Fact]
    public void WindowsServicesAreDistinguishedFromThirdPartyOnes()
    {
        var output = string.Join('\n',
            Row("BITS", "BITS", "Running", "Manual", null),
            Row("AcmeUpdater", "Acme Updater", "Stopped", "Auto", null));

        var services = SystemInventoryService.ParseServices(output);

        Assert.True(services.Single(s => s.Name == "BITS").IsWindowsService);
        Assert.False(services.Single(s => s.Name == "AcmeUpdater").IsWindowsService);
    }

    [Fact]
    public void ADisabledServiceIsSeparatedFromTheRest()
    {
        var output = string.Join('\n',
            Row("Old", "Old", "Stopped", "Disabled", null),
            Row("New", "New", "Running", "Auto", null));

        var disabled = SystemInventoryService.ParseServices(output).Where(s => s.IsDisabled).ToList();

        Assert.Single(disabled);
        Assert.Equal("Old", disabled[0].Name);
    }

    [Fact]
    public void ServiceReportCountsWhatIsRunning()
    {
        var output = string.Join('\n',
            Row("A", "A", "Running", "Auto", null),
            Row("B", "B", "Stopped", "Auto", null),
            Row("C", "C", "Running", "Manual", null));
        var report = new ServiceReport(SystemInventoryService.ParseServices(output), [], []);

        Assert.Equal(3, report.Services.Count);
        Assert.Equal(2, report.RunningCount);
        Assert.Contains("2 running", report.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyServiceInventoryDoesNotClaimEverythingIsFine()
    {
        Assert.Equal("No services were returned.", new ServiceReport([], [], []).Summary);
    }

    [Fact]
    public void GarbageOutputYieldsAnEmptyInventoryRatherThanThrowing()
    {
        // The encoded format has no parse step that can throw, so malformed input degrades to "nothing found".
        Assert.Empty(SystemInventoryService.ParseServices("]not json["));
        Assert.Empty(SystemInventoryService.ParseServices("\t\t\t"));
    }

    [Fact]
    public void AFieldThatIsNotValidBase64LosesOnlyThatField()
    {
        // A row whose shape changed should cost one field, not the whole inventory. The bad field here is the
        // description, the last column; the name and status still come through.
        var output = string.Join('\t',
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("AcmeSvc")),
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Acme Service")),
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Running")),
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("Auto")),
            "!!notbase64!!");

        var service = SystemInventoryService.ParseServices(output).Single();

        Assert.Equal("AcmeSvc", service.Name);
        Assert.True(service.IsRunning);
        Assert.Null(service.Description);
    }

    // --- Storage health ----------------------------------------------------

    private static string DiskRow(string name, string media, string bus, string health, string operational, string size, string temp, string hours) =>
        string.Join('\t', new[] { name, media, bus, health, operational, size, temp, hours }
            .Select(f => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(f))));

    [Fact]
    public void ADiskReportingWarningIsAProblem()
    {
        var disk = StorageHealthService.ParseDisks(DiskRow("Disk 0", "HDD", "SATA", "Warning", "OK", "500000000000", "42", "9000")).Single();

        Assert.True(disk.IsProblem);
        Assert.False(disk.IsUnspecified);
    }

    [Theory]
    [InlineData("Warning")]
    [InlineData("Unhealthy")]
    [InlineData("Failed")]
    [InlineData("Unreachable")]
    public void OnlyAnExplicitBadStatusCountsAsAProblem(string health)
    {
        var disk = StorageHealthService.ParseDisks(DiskRow("Disk 0", "SSD", "NVMe", health, "OK", "100", "", "")).Single();

        Assert.True(disk.IsProblem);
    }

    [Fact]
    public void ADiskWithNoSmartDataIsUnknownRatherThanHealthy()
    {
        // "Unspecified" is what Windows reports for a virtual disk, a RAID volume, or a slot the driver cannot
        // reach. Calling that healthy would be a claim nobody made.
        var disk = StorageHealthService.ParseDisks(DiskRow("Virtual Disk", "Unspecified", "File Backed Virtual", "Unspecified", "OK", "0", "", "")).Single();

        Assert.True(disk.IsUnspecified);
        Assert.False(disk.IsProblem);
        Assert.Contains("no health data", disk.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AHealthyDiskReportsNoProblem()
    {
        var disk = StorageHealthService.ParseDisks(DiskRow("Disk 0", "SSD", "NVMe", "Healthy", "OK", "1000", "35", "100")).Single();

        Assert.False(disk.IsProblem);
        Assert.False(disk.IsUnspecified);
        Assert.Equal(35, disk.TemperatureCelsius);
        Assert.Equal(100, disk.PowerOnHours);
    }

    [Fact]
    public void AbsentTemperatureAndHoursReadAsUnknownRatherThanZero()
    {
        // A missing counter is not a reading of zero, and reporting zero would put an SSD at 0 degrees.
        var disk = StorageHealthService.ParseDisks(DiskRow("Disk 0", "SSD", "SATA", "Healthy", "OK", "1000", "", "")).Single();

        Assert.Null(disk.TemperatureCelsius);
        Assert.Null(disk.PowerOnHours);
    }

    [Fact]
    public void StorageSummaryCountsProblemsAndUnknownsSeparately()
    {
        var disks = StorageHealthService.ParseDisks(string.Join('\n',
            DiskRow("Disk 0", "SSD", "NVMe", "Healthy", "OK", "1000", "35", "100"),
            DiskRow("Disk 1", "HDD", "SATA", "Warning", "Degraded", "2000", "45", "5000"),
            DiskRow("Virtual Disk", "Unspecified", "File Backed Virtual", "Unspecified", "OK", "0", "", "")));
        var report = new StorageFootprintReport(disks, [], 0);

        Assert.Equal(1, report.ProblemDiskCount);
        Assert.Equal(1, report.UnknownDiskCount);
        Assert.Contains("1 reporting a problem", report.Summary, StringComparison.Ordinal);
        Assert.Contains("1 with no health data", report.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void AFailedStorageQueryIsNotReportedAsHealthyStorage()
    {
        var report = new StorageFootprintReport([], [], 0, QueryFailed: true);

        Assert.Contains("could not be read", report.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Used Shadow Storage: 1.20 GB", 1288490188L)]
    [InlineData("Used Shadow Storage: 512.00 MB", 536870912L)]
    [InlineData("Used Shadow Storage: 2.00 TB", 2199023255552L)]
    [InlineData("Used Shadow Storage: 4096.00 KB", 4194304L)]
    public void ShadowStorageSizeIsScaledByItsOwnUnit(string line, long expected)
    {
        // vssadmin reports a human-formatted size. Reading "1.20" as bytes would report a rounding error as a
        // measurement.
        Assert.Equal(expected, StorageHealthService.ParseUsedShadowStorageBytes(line));
    }

    [Fact]
    public void ShadowStorageWithNoFigureYieldsNothingRatherThanAGuess()
    {
        Assert.Equal(0, StorageHealthService.ParseUsedShadowStorageBytes("no shadow storage configured"));
        Assert.Equal(0, StorageHealthService.ParseUsedShadowStorageBytes(""));
    }

    [Fact]
    public void AFootprintIsReportedAsSomethingTheUserOwnsNotAsJunk()
    {
        var entry = new FootprintEntry("Hibernation file", @"C:\hiberfil.sys", 8L * 1024 * 1024 * 1024,
            "Created so Fast Startup and hibernation work. Removing it disables both.", true);

        var report = new StorageFootprintReport([], [entry], entry.Bytes);

        // The word "junk" or "waste" would be a judgement the user has not asked for.
        Assert.DoesNotContain("junk", report.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("waste", report.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("reclaimable system footprints", report.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void NoDiskRowWithoutANameIsInvented()
    {
        Assert.Empty(StorageHealthService.ParseDisks(DiskRow("", "SSD", "NVMe", "Healthy", "OK", "1", "", "")));
        Assert.Empty(StorageHealthService.ParseDisks(""));
        Assert.Empty(StorageHealthService.ParseDisks(null));
    }

    [Theory]
    [InlineData("storage-health")]
    public void TheStorageHealthOperationIsReadOnlyAndCommunityTier(string id)
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            var contract = container.Catalog.ContractFor(id);

            Assert.NotNull(contract);
            // It reports and removes nothing, so it can never need a preview or elevation.
            Assert.Equal(OperationRisk.ReadOnly, contract!.Risk);
            Assert.Equal(ProTier.Community, contract.MinimumTier);
            Assert.False(contract.RequiresElevation);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }

    [Theory]
    [InlineData("security-posture")]
    [InlineData("scheduled-tasks")]
    [InlineData("service-inventory")]
    public void TheNewInventoryOperationsAreReadOnlyAndCommunityTier(string id)
    {
        var root = NewRoot();
        try
        {
            var container = ServiceContainer.Create(root);
            var contract = container.Catalog.ContractFor(id);

            Assert.NotNull(contract);
            // Inventory only. Nothing here may ever need a preview, and nothing may be Pro-only.
            Assert.Equal(OperationRisk.ReadOnly, contract!.Risk);
            Assert.Equal(ProTier.Community, contract.MinimumTier);
            Assert.False(contract.RequiresElevation);
        }
        finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
    }
}
