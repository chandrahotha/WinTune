using WinTune.Services;

namespace WinTune.Tests;

public sealed class SecurityServiceTests
{
    [Fact]
    public void ReadFalseProperties_ReturnsOnlyPropertiesThatAreJsonFalse()
    {
        var props = SecurityService.ReadFalseProperties("{\"AMServiceEnabled\":true,\"RealTimeProtectionEnabled\":false,\"AntivirusEnabled\":true}");

        Assert.Single(props);
        Assert.Equal("RealTimeProtectionEnabled", props[0]);
    }

    [Fact]
    public void ReadFalseProperties_AllTrueOrInvalidInput_ReturnsEmpty()
    {
        Assert.Empty(SecurityService.ReadFalseProperties("{\"AMServiceEnabled\":true,\"AntivirusEnabled\":true}"));
        Assert.Empty(SecurityService.ReadFalseProperties("not json"));
        Assert.Empty(SecurityService.ReadFalseProperties(""));
        Assert.Empty(SecurityService.ReadFalseProperties(null!));
    }

    [Fact]
    public void ReadDisabledProfiles_ReturnsOnlyProfilesWithEnabledFalse()
    {
        var json = "[{\"Name\":\"Domain\",\"Enabled\":true},{\"Name\":\"Private\",\"Enabled\":false},{\"Name\":\"Public\",\"Enabled\":false}]";

        var disabled = SecurityService.ReadDisabledProfiles(json);

        Assert.Equal(2, disabled.Count);
        Assert.Contains("Private", disabled);
        Assert.Contains("Public", disabled);
    }

    [Fact]
    public void ReadDisabledProfiles_AllEnabledOrInvalidInput_ReturnsEmpty()
    {
        Assert.Empty(SecurityService.ReadDisabledProfiles("[{\"Name\":\"Domain\",\"Enabled\":true}]"));
        Assert.Empty(SecurityService.ReadDisabledProfiles("not json"));
        Assert.Empty(SecurityService.ReadDisabledProfiles(null!));
    }
}
