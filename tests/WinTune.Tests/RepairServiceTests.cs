using WinTune.Services;

namespace WinTune.Tests;

public sealed class RepairServiceTests
{
    [Fact]
    public void ParseServiceStatuses_ParsesArrayWithStringStatuses()
    {
        var json = "[{\"Name\":\"wuauserv\",\"Status\":\"Running\",\"StartType\":\"Automatic\"},{\"Name\":\"bits\",\"Status\":\"Stopped\",\"StartType\":\"Manual\"}]";

        var rows = RepairService.ParseServiceStatuses(json);

        Assert.Equal(2, rows.Count);
        Assert.Equal("Running", rows[0].Status);
        Assert.Equal("Stopped", rows[1].Status);
    }

    [Fact]
    public void ParseServiceStatuses_ParsesNumericEnumStatuses()
    {
        var rows = RepairService.ParseServiceStatuses("{\"Name\":\"bits\",\"Status\":4,\"StartType\":\"Manual\"}");

        Assert.Single(rows);
        Assert.Equal("Running", rows[0].Status);
    }

    [Fact]
    public void ParseServiceStatuses_InvalidInput_ReturnsEmpty()
    {
        Assert.Empty(RepairService.ParseServiceStatuses("not json"));
        Assert.Empty(RepairService.ParseServiceStatuses(""));
        Assert.Empty(RepairService.ParseServiceStatuses(null!));
    }

    [Fact]
    public void ServicesRunning_RequiresEveryServicePresentAndRunning()
    {
        var running = RepairService.ParseServiceStatuses("[{\"Name\":\"wuauserv\",\"Status\":\"Running\"},{\"Name\":\"bits\",\"Status\":\"Running\"}]");
        var stopped = RepairService.ParseServiceStatuses("[{\"Name\":\"wuauserv\",\"Status\":\"Running\"},{\"Name\":\"bits\",\"Status\":\"Stopped\"}]");
        var missing = RepairService.ParseServiceStatuses("[{\"Name\":\"wuauserv\",\"Status\":\"Running\"}]");
        string[] names = ["wuauserv", "bits"];

        Assert.True(RepairService.ServicesRunning(names, running));
        Assert.False(RepairService.ServicesRunning(names, stopped));
        Assert.False(RepairService.ServicesRunning(names, missing));
        Assert.False(RepairService.ServicesRunning(names, RepairService.ParseServiceStatuses("not json")));
    }

    [Fact]
    public void ParseSfcVerdict_RecognizesDocumentedOutcomes()
    {
        Assert.Equal(SfcVerdict.NoViolations, RepairService.ParseSfcVerdict("Windows Resource Protection did not find any integrity violations."));
        Assert.Equal(SfcVerdict.Repaired, RepairService.ParseSfcVerdict("Windows Resource Protection found corrupt files and successfully repaired them."));
        Assert.Equal(SfcVerdict.Unrepaired, RepairService.ParseSfcVerdict("Windows Resource Protection found corrupt files but was unable to fix some of them."));
        Assert.Equal(SfcVerdict.CouldNotRun, RepairService.ParseSfcVerdict("Windows Resource Protection could not perform the requested operation."));
    }

    [Fact]
    public void ParseSfcVerdict_StripsUtf16NullBytesFromRedirectedOutput()
    {
        // sfc.exe emits UTF-16 when its output is redirected, so the captured text arrives NUL-separated.
        const string utf16 = "W\0i\0n\0d\0o\0w\0s\0 \0R\0e\0s\0o\0u\0r\0c\0e\0 \0P\0r\0o\0t\0e\0c\0t\0i\0o\0n\0 \0d\0i\0d\0 \0n\0o\0t\0 \0f\0i\0n\0d\0 \0a\0n\0y\0 \0i\0n\0t\0e\0g\0r\0i\0t\0y\0 \0v\0i\0o\0l\0a\0t\0i\0o\0n\0s\0.\0";

        Assert.Equal(SfcVerdict.NoViolations, RepairService.ParseSfcVerdict(utf16));
    }

    [Fact]
    public void ParseSfcVerdict_UnrecognizedOutput_ReturnsUnknownSoTheExitCodeIsUsed()
    {
        Assert.Equal(SfcVerdict.Unknown, RepairService.ParseSfcVerdict(""));
        Assert.Equal(SfcVerdict.Unknown, RepairService.ParseSfcVerdict(null!));
        Assert.Equal(SfcVerdict.Unknown, RepairService.ParseSfcVerdict("Der Windows-Ressourcenschutz hat keine Integritätsverletzungen gefunden."));
    }

    [Fact]
    public void IndicatesComponentStoreCorruption_ReadsDocumentedDismVerdicts()
    {
        Assert.False(RepairService.IndicatesComponentStoreCorruption("No component store corruption detected.\nThe operation completed successfully."));
        Assert.True(RepairService.IndicatesComponentStoreCorruption("The component store is repairable.\nThe operation completed successfully."));
        Assert.True(RepairService.IndicatesComponentStoreCorruption("The component store is not repairable."));
        Assert.False(RepairService.IndicatesComponentStoreCorruption("The operation completed successfully."));
        Assert.False(RepairService.IndicatesComponentStoreCorruption(""));
    }

    [Fact]
    public void ParseServiceStatuses_LogsWarningWhenContextSupplied()
    {
        var log = Path.Combine(Path.GetTempPath(), $"wintune-test-repair-{Guid.NewGuid():N}.jsonl");
        try
        {
            var logger = new WinTune.Infrastructure.JsonlLogger(log);
            var ctx = new WinTune.Services.OperationContext("test", logger);
            var rows = RepairService.ParseServiceStatuses("invalid json", ctx);
            Assert.Empty(rows);
            Assert.Contains(ctx.Events, e => e.Severity == WinTune.Models.DiagnosticSeverity.Warning && e.Message.Contains("Failed to parse service status JSON"));
        }
        finally
        {
            try { if (File.Exists(log)) File.Delete(log); } catch { }
        }
    }

    [Fact]
    public void Scripts_ContainWarningMarkersInsteadOfSilentSwallowing()
    {
        var prune = RepairService.PruneStaleStoreBackupsScript(@"C:\Windows", 7);
        Assert.Contains("WINTUNE-PRUNE-WARN=", prune);

        var stage = RepairService.StopServicesAndStageScript(@"C:\Windows\SoftwareDistribution", "backup");
        Assert.Contains("WINTUNE-RECOVERY-WARN=", stage);

        var start = RepairService.StartServicesScript(["wuauserv"]);
        Assert.Contains("WINTUNE-START-WARN=", start);
    }
}
