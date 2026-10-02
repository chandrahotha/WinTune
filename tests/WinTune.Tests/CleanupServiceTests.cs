using WinTune.Services;

namespace WinTune.Tests;

public sealed class CleanupServiceTests
{
    [Theory]
    [InlineData(0, "0.0 B")]
    [InlineData(1024, "1.0 KB")]
    [InlineData(1024 * 1024, "1.0 MB")]
    [InlineData(1024L * 1024 * 1024, "1.0 GB")]
    public void FormatBytes_ReturnsExpected(long bytes, string expected)
    {
        Assert.Equal(expected, CleanupService.FormatBytes(bytes));
    }
}
