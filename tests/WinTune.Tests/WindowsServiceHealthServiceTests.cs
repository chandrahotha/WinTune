using WinTune.Services;

namespace WinTune.Tests;

public class WindowsServiceHealthServiceTests
{
    [Fact]
    public void ParseServiceStates_ParsesArrayOfServices()
    {
        var json = "[{\"Name\":\"bits\",\"DisplayName\":\"Background Intelligent Transfer Service\",\"State\":\"Running\",\"StartMode\":\"Automatic\"}," +
                   "{\"Name\":\"wuauserv\",\"DisplayName\":\"Windows Update\",\"State\":\"Stopped\",\"StartMode\":\"Manual\"}]";

        var rows = WindowsServiceHealthService.ParseServiceStates(json);

        Assert.Equal(2, rows.Count);
        Assert.Equal("Running", rows[0].State);
        Assert.Equal("Manual", rows[1].StartMode);
    }

    [Fact]
    public void ParseServiceStates_ParsesSingleServiceObject()
    {
        var rows = WindowsServiceHealthService.ParseServiceStates("{\"Name\":\"Dhcp\",\"DisplayName\":\"DHCP Client\",\"State\":\"Running\",\"StartMode\":\"Automatic\"}");

        Assert.Single(rows);
        Assert.Equal("Dhcp", rows[0].Name);
    }

    [Fact]
    public void ParseServiceStates_ReturnsEmpty_ForInvalidInput()
    {
        Assert.Empty(WindowsServiceHealthService.ParseServiceStates("not json"));
        Assert.Empty(WindowsServiceHealthService.ParseServiceStates(""));
        Assert.Empty(WindowsServiceHealthService.ParseServiceStates(null!));
    }
}
