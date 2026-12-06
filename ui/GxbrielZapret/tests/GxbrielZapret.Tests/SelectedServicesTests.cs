using GxbrielZapret.Models;
using GxbrielZapret.Services.Network;
using Xunit;

namespace GxbrielZapret.Tests;

public sealed class SelectedServicesTests
{
    [Fact]
    public void DefaultSelectionIsYouTubeAndDiscord()
    {
        Assert.Equal(AutoScope.Both, SelectedServicesExt.Default.ToAutoScope());
        Assert.True(SelectedServicesExt.Default.Includes(SelectedServices.YouTube));
        Assert.True(SelectedServicesExt.Default.Includes(SelectedServices.Discord));
        Assert.False(SelectedServicesExt.Default.Includes(SelectedServices.Telegram));
    }

    [Theory]
    [InlineData(SelectedServices.YouTube, AutoScope.YouTube)]
    [InlineData(SelectedServices.Discord, AutoScope.Discord)]
    [InlineData(SelectedServices.YouTube | SelectedServices.Discord, AutoScope.Both)]
    public void WebSelectionMapsToAutoScope(SelectedServices selected, AutoScope expected) =>
        Assert.Equal(expected, selected.ToAutoScope());

    [Theory]
    [InlineData(SelectedServices.None)]
    [InlineData(SelectedServices.Telegram)]
    [InlineData(SelectedServices.LeagueOfLegends)]
    [InlineData(SelectedServices.Fortnite)]
    public void NonWebSelectionDoesNotCreateAnEngineScope(SelectedServices selected) =>
        Assert.Null(selected.ToAutoScope());

    [Fact]
    public async Task ScopedHealthProbeDoesNotProbeOrOverwriteUnselectedService()
    {
        int discordCalls = 0;
        int youtubeCalls = 0;
        using var monitor = new ServiceHealthMonitor(
            _ => { discordCalls++; return Task.FromResult<(bool?, string)>((true, "discord ok")); },
            _ => { youtubeCalls++; return Task.FromResult<(bool?, string)>((false, "youtube failed")); });

        var snapshot = await monitor.ProbeAllAsync(CancellationToken.None, AutoScope.Discord);

        Assert.Equal(1, discordCalls);
        Assert.Equal(0, youtubeCalls);
        Assert.Equal(ServiceHealthState.Working, snapshot.Discord);
        Assert.Equal(ServiceHealthState.NotChecked, snapshot.YouTube);
    }
}
