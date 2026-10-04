using WinTune.Infrastructure;

namespace WinTune.Tests;

/// <summary>
/// The batched elevated scripts run several Windows commands inside one session, so each command's result
/// is recovered from a marker line rather than from a process exit code. These tests pin that contract,
/// including the fail-closed case where a marker is missing entirely.
/// </summary>
public sealed class MarkerReaderTests
{
    [Fact]
    public void ReadInt_ReturnsTheValueThatFollowsTheMarker()
    {
        Assert.Equal(0, MarkerReader.ReadInt("noise\nWINTUNE-FLUSH-EXIT=0\nmore noise", "WINTUNE-FLUSH-EXIT="));
        Assert.Equal(5, MarkerReader.ReadInt("  WINTUNE-RENEW-EXIT=5  ", "WINTUNE-RENEW-EXIT="));
        Assert.Equal(87, MarkerReader.ReadInt("WINTUNE-IP-RESET-EXIT=87", "WINTUNE-IP-RESET-EXIT="));
    }

    [Fact]
    public void ReadInt_ReturnsMinusOneWhenTheMarkerIsMissingOrUnreadable()
    {
        // -1 is the fail-closed value: a batch that produced no marker must never look like success.
        Assert.Equal(-1, MarkerReader.ReadInt("nothing here", "WINTUNE-FLUSH-EXIT="));
        Assert.Equal(-1, MarkerReader.ReadInt("WINTUNE-FLUSH-EXIT=not-a-number", "WINTUNE-FLUSH-EXIT="));
        Assert.Equal(-1, MarkerReader.ReadInt(string.Empty, "WINTUNE-FLUSH-EXIT="));
    }

    [Fact]
    public void ReadLong_ReturnsTheValueThatFollowsTheMarker()
    {
        Assert.Equal(1024L, MarkerReader.ReadLong("noise\nWINTUNE-SPOOL-CLEARED-BYTES=1024\nmore noise", "WINTUNE-SPOOL-CLEARED-BYTES="));
        Assert.Equal(5368709120L, MarkerReader.ReadLong("WINTUNE-SPOOL-CLEARED-BYTES=5368709120", "WINTUNE-SPOOL-CLEARED-BYTES="));
    }

    [Fact]
    public void ReadLong_ReturnsMinusOneWhenTheMarkerIsMissingOrUnreadable()
    {
        Assert.Equal(-1L, MarkerReader.ReadLong("nothing here", "WINTUNE-SPOOL-CLEARED-BYTES="));
        Assert.Equal(-1L, MarkerReader.ReadLong("WINTUNE-SPOOL-CLEARED-BYTES=invalid", "WINTUNE-SPOOL-CLEARED-BYTES="));
        Assert.Equal(-1L, MarkerReader.ReadLong(string.Empty, "WINTUNE-SPOOL-CLEARED-BYTES="));
    }

    [Fact]
    public void ReadInt_DistinguishesPerDriveMarkers()
    {
        const string output = "WINTUNE-ANALYZE-EXIT=C:=0\nWINTUNE-ANALYZE-EXIT=D:=5\nWINTUNE-ANALYZE-EXIT=E:=7";

        Assert.Equal(0, MarkerReader.ReadInt(output, "WINTUNE-ANALYZE-EXIT=C:="));
        Assert.Equal(5, MarkerReader.ReadInt(output, "WINTUNE-ANALYZE-EXIT=D:="));
        Assert.Equal(7, MarkerReader.ReadInt(output, "WINTUNE-ANALYZE-EXIT=E:="));
        Assert.Equal(-1, MarkerReader.ReadInt(output, "WINTUNE-ANALYZE-EXIT=F:="));
    }

    [Fact]
    public void ReadLines_ReturnsEveryMatchingTrimmedLine()
    {
        const string output = "  WINTUNE-STOP-FAILED=Audiosrv  \nWINTUNE-START-FAILED=bthserv\nunrelated";
        string[] stop = ["WINTUNE-STOP-FAILED=Audiosrv"];
        string[] start = ["WINTUNE-START-FAILED=bthserv"];

        Assert.Equal(stop, MarkerReader.ReadLines(output, "WINTUNE-STOP-FAILED="));
        Assert.Equal(start, MarkerReader.ReadLines(output, "WINTUNE-START-FAILED="));
        Assert.Empty(MarkerReader.ReadLines(output, "WINTUNE-NEVER-EMITTED="));
    }

    // --- The script ↔ reader contract --------------------------------------

    [Fact]
    public void EveryElevatedScriptEmitsExactlyTheMarkersItsReaderParses()
    {
        // These paths run only under an interactive UAC approval, so a mismatch between what a script writes
        // and what the C# side reads would survive every test and fail only on a user's machine. Each script
        // is therefore asserted against the exact marker constant its service parses with - including the
        // prefix, which is how a wrong-but-consistent name (the scripts once emitted "WINKKIT-", a previous
        // product's typo) could otherwise ship unnoticed forever.
        var internet = WinTune.Services.NetworkService.InternetRepairScript();
        Assert.Contains(WinTune.Services.NetworkService.FlushExitMarker, internet, StringComparison.Ordinal);
        Assert.Contains(WinTune.Services.NetworkService.RenewExitMarker, internet, StringComparison.Ordinal);

        var reset = WinTune.Services.NetworkService.DeepResetScript();
        Assert.Contains(WinTune.Services.NetworkService.WinsockExitMarker, reset, StringComparison.Ordinal);
        Assert.Contains(WinTune.Services.NetworkService.IpResetExitMarker, reset, StringComparison.Ordinal);

        var optimize = WinTune.Services.OptimizationService.OptimizeDrivesScript(["C:"]);
        // The defrag script composes its per-drive markers at run time ('…-EXIT=' + $drive + '='), so the
        // contract that can be pinned statically is the prefix constant the script and the parser share.
        Assert.Contains(WinTune.Services.OptimizationService.AnalyzeExitPrefix, optimize, StringComparison.Ordinal);
        Assert.Contains(WinTune.Services.OptimizationService.OptimizeExitPrefix, optimize, StringComparison.Ordinal);

        var printer = WinTune.Services.PeripheralRepairService.RepairPrinterScript();
        Assert.Contains(WinTune.Services.PeripheralRepairService.SpoolStopMarker, printer, StringComparison.Ordinal);
        Assert.Contains(WinTune.Services.PeripheralRepairService.SpoolClearedMarker, printer, StringComparison.Ordinal);
        Assert.Contains(WinTune.Services.PeripheralRepairService.SpoolStartMarker, printer, StringComparison.Ordinal);

        var restart = WinTune.Services.PeripheralRepairService.RestartServicesScript(["Audiosrv"]);
        Assert.Contains(WinTune.Services.PeripheralRepairService.StopFailedMarker, restart, StringComparison.Ordinal);
        Assert.Contains(WinTune.Services.PeripheralRepairService.StartFailedMarker, restart, StringComparison.Ordinal);
    }

    [Fact]
    public void TheMarkerPrefixCarriesThisProductsName()
    {
        // The prefix is product identity in every log line an elevated run leaves behind, and the readers and
        // the scripts derive from the same constant. Anything but this product's name here is a leftover from
        // another codebase.
        Assert.Equal("WINTUNE-", MarkerReader.Prefix);
    }
}
