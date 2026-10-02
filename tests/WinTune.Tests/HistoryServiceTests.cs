using WinTune.Services;

namespace WinTune.Tests;

public class HistoryServiceTests
{
    [Fact]
    public void EmptyHistoryIsReadable()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var service = new HistoryService(dir);
        Assert.Empty(service.Read());
    }
}
