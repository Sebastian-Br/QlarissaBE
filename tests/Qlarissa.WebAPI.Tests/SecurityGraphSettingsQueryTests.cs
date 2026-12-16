using Qlarissa.WebAPI.Models.Settings.Graph;

namespace Qlarissa.WebAPI.Tests;

public class SecurityGraphSettingsQueryTests
{
    [Fact]
    public void HasAnySettings_IsFalseOnlyWhenNothingWasSupplied()
    {
        Assert.False(new SecurityGraphSettingsQuery().HasAnySettings());

        Assert.True(new SecurityGraphSettingsQuery { AsTotalReturn = false }.HasAnySettings());
        Assert.True(new SecurityGraphSettingsQuery { TotalReturnBaseValue = 100 }.HasAnySettings());
        Assert.True(new SecurityGraphSettingsQuery { StartDate = new DateOnly(2025, 1, 1) }.HasAnySettings());
        Assert.True(new SecurityGraphSettingsQuery { EndDate = new DateOnly(2025, 1, 1) }.HasAnySettings());
        Assert.True(new SecurityGraphSettingsQuery { Start = 1 }.HasAnySettings());
        Assert.True(new SecurityGraphSettingsQuery { End = 1 }.HasAnySettings());
    }
}
