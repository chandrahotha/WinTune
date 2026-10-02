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
        Assert.Equal(0, MarkerReader.ReadInt("noise\nWINKKIT-FLUSH-EXIT=0\nmore noise", "WINKKIT-FLUSH-EXIT="));
        Assert.Equal(5, MarkerReader.ReadInt("  WINKKIT-RENEW-EXIT=5  ", "WINKKIT-RENEW-EXIT="));
        Assert.Equal(87, MarkerReader.ReadInt("WINKKIT-IP-RESET-EXIT=87", "WINKKIT-IP-RESET-EXIT="));
    }

    [Fact]
    public void ReadInt_ReturnsMinusOneWhenTheMarkerIsMissingOrUnreadable()
    {
        // -1 is the fail-closed value: a batch that produced no marker must never look like success.
        Assert.Equal(-1, MarkerReader.ReadInt("nothing here", "WINKKIT-FLUSH-EXIT="));
        Assert.Equal(-1, MarkerReader.ReadInt("WINKKIT-FLUSH-EXIT=not-a-number", "WINKKIT-FLUSH-EXIT="));
        Assert.Equal(-1, MarkerReader.ReadInt(string.Empty, "WINKKIT-FLUSH-EXIT="));
    }

    [Fact]
    public void ReadLong_ReturnsTheValueThatFollowsTheMarker()
    {
        Assert.Equal(1024L, MarkerReader.ReadLong("noise\nWINKKIT-SPOOL-CLEARED-BYTES=1024\nmore noise", "WINKKIT-SPOOL-CLEARED-BYTES="));
        Assert.Equal(5368709120L, MarkerReader.ReadLong("WINKKIT-SPOOL-CLEARED-BYTES=5368709120", "WINKKIT-SPOOL-CLEARED-BYTES="));
    }

    [Fact]
    public void ReadLong_ReturnsMinusOneWhenTheMarkerIsMissingOrUnreadable()
    {
        Assert.Equal(-1L, MarkerReader.ReadLong("nothing here", "WINKKIT-SPOOL-CLEARED-BYTES="));
        Assert.Equal(-1L, MarkerReader.ReadLong("WINKKIT-SPOOL-CLEARED-BYTES=invalid", "WINKKIT-SPOOL-CLEARED-BYTES="));
        Assert.Equal(-1L, MarkerReader.ReadLong(string.Empty, "WINKKIT-SPOOL-CLEARED-BYTES="));
    }

    [Fact]
    public void ReadInt_DistinguishesPerDriveMarkers()
    {
        const string output = "WINKKIT-ANALYZE-EXIT=C:=0\nWINKKIT-ANALYZE-EXIT=D:=5\nWINKKIT-ANALYZE-EXIT=E:=7";

        Assert.Equal(0, MarkerReader.ReadInt(output, "WINKKIT-ANALYZE-EXIT=C:="));
        Assert.Equal(5, MarkerReader.ReadInt(output, "WINKKIT-ANALYZE-EXIT=D:="));
        Assert.Equal(7, MarkerReader.ReadInt(output, "WINKKIT-ANALYZE-EXIT=E:="));
        Assert.Equal(-1, MarkerReader.ReadInt(output, "WINKKIT-ANALYZE-EXIT=F:="));
    }

    [Fact]
    public void ReadLines_ReturnsEveryMatchingTrimmedLine()
    {
        const string output = "  WINKKIT-STOP-FAILED=Audiosrv  \nWINKKIT-START-FAILED=bthserv\nunrelated";
        string[] stop = ["WINKKIT-STOP-FAILED=Audiosrv"];
        string[] start = ["WINKKIT-START-FAILED=bthserv"];

        Assert.Equal(stop, MarkerReader.ReadLines(output, "WINKKIT-STOP-FAILED="));
        Assert.Equal(start, MarkerReader.ReadLines(output, "WINKKIT-START-FAILED="));
        Assert.Empty(MarkerReader.ReadLines(output, "WINKKIT-NEVER-EMITTED="));
    }
}
