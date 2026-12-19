using GxbrielZapret.Services.Infrastructure;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class DashboardSettingsTests
{
    [Theory]
    [InlineData(null, "system")]
    [InlineData("invalid", "system")]
    [InlineData("system", "system")]
    [InlineData("light", "light")]
    [InlineData("dark", "dark")]
    public void ThemeModeIsNormalized(string? input, string expected)
    {
        Assert.Equal(expected, ThemeService.Normalize(input));
    }

    [Fact]
    public void ResetPreservesAppearanceAndServicePriorities()
    {
        var settings = new AppSettings
        {
            ThemeMode = "light",
            ServicePriorityLevels = new() { ["YouTube"] = 2 }
        };
        var reset = SettingsService.BuildReset(settings);
        Assert.Equal("light", reset.ThemeMode);
        Assert.Equal(2, reset.ServicePriorityLevels["YouTube"]);
        Assert.NotSame(settings.ServicePriorityLevels, reset.ServicePriorityLevels);
    }
}
