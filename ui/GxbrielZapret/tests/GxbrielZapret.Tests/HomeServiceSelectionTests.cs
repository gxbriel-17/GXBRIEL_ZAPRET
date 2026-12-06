using GxbrielZapret.Models;
using GxbrielZapret.Services.Infrastructure;
using GxbrielZapret.Services.Network;
using Xunit;

namespace GxbrielZapret.Tests;

public class HomeServiceSelectionTests
{
    [Theory]
    [InlineData(HomeServiceSelection.YouTube, AutoScope.YouTube)]
    [InlineData(HomeServiceSelection.Discord, AutoScope.Discord)]
    [InlineData(HomeServiceSelection.YouTube | HomeServiceSelection.Discord, AutoScope.Both)]
    [InlineData(HomeServiceSelection.Telegram, null)]
    [InlineData(HomeServiceSelection.LeagueOfLegends | HomeServiceSelection.Fortnite, null)]
    [InlineData(HomeServiceSelection.None, null)]
    public void ToAutoScope_MapsOnlyYoutubeAndDiscord(HomeServiceSelection selection, AutoScope? expected)
    {
        Assert.Equal(expected, HomeServiceSelectionRules.ToAutoScope(selection));
    }

    [Theory]
    [InlineData(HomeServiceSelection.None, HomePrimaryAction.SelectServices)]
    [InlineData(HomeServiceSelection.Telegram, HomePrimaryAction.ToggleTelegramProxy)]
    [InlineData(HomeServiceSelection.LeagueOfLegends, HomePrimaryAction.CheckSelectedServices)]
    [InlineData(HomeServiceSelection.YouTube | HomeServiceSelection.Telegram, HomePrimaryAction.ManageDpiServices)]
    public void PrimaryActionNeverStartsDpiScanForTelegramOrGamesAlone(
        HomeServiceSelection selection,
        HomePrimaryAction expected)
    {
        Assert.Equal(expected, HomeServiceSelectionRules.PrimaryAction(selection));
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    public void ScopeChangeIsDeferredWhileEngineOrOperationIsActive(
        bool isRunning, bool isRecovering, bool operationActive, bool expected) =>
        Assert.Equal(expected, HomeServiceSelectionRules.ShouldApplyScope(isRunning, isRecovering, operationActive));

    [Fact]
    public async Task HealthProbeOnlyCallsTargetsInSelectedScope()
    {
        int discordCalls = 0;
        int youtubeCalls = 0;
        using var monitor = new ServiceHealthMonitor(
            (CancellationToken _) =>
            {
                discordCalls++;
                return Task.FromResult<(bool? ok, string details)>((true, "gateway"));
            },
            (CancellationToken _) =>
            {
                youtubeCalls++;
                return Task.FromResult<(bool? ok, string details)>((true, "video"));
            });

        var result = await monitor.ProbeScopeAsync(AutoScope.YouTube, CancellationToken.None);

        Assert.Equal(0, discordCalls);
        Assert.Equal(1, youtubeCalls);
        Assert.Equal(ServiceHealthState.NotChecked, result.Discord);
        Assert.Equal(ServiceHealthState.Working, result.YouTube);
    }

    [Fact]
    public void MigrationPreservesExistingOptInsWithoutEnablingNewMechanisms()
    {
        var settings = new AppSettings
        {
            SchemaVersion = 6,
            DesiredTelegramEnabled = true,
            TelegramActual = "RUNNING",
            FortniteBypass = false,
            LeagueTcp2099Bypass = false,
            RiotEntitlementsBypass = false,
            RiotXmppChatBypass = false,
            GameFilter = false
        };

        Assert.True(SettingsService.MigrateInMemory(settings));

        Assert.True(settings.HomeServiceSelectionConfigured);
        Assert.Equal(HomeServiceSelection.Default | HomeServiceSelection.Telegram, settings.SelectedHomeServices);
        Assert.True(settings.DesiredTelegramEnabled);
        Assert.Equal("RUNNING", settings.TelegramActual);
        Assert.False(settings.FortniteBypass);
        Assert.False(settings.GameFilter);
        Assert.Equal(7, settings.SchemaVersion);
    }

    [Fact]
    public void FactoryResetPreservesTheDisplaySelectionAndConfigurationState()
    {
        var current = new AppSettings
        {
            SelectedHomeServices = HomeServiceSelection.YouTube | HomeServiceSelection.Telegram,
            HomeServiceSelectionConfigured = true
        };

        var reset = SettingsService.BuildReset(current);

        Assert.Equal(current.SelectedHomeServices, reset.SelectedHomeServices);
        Assert.True(reset.HomeServiceSelectionConfigured);
    }

    [Fact]
    public void SanitizeRemovesUnknownSelectionBits()
    {
        var invalid = (HomeServiceSelection)0x4000 | HomeServiceSelection.YouTube;

        Assert.Equal(HomeServiceSelection.YouTube, HomeServiceSelectionRules.Sanitize(invalid));
    }
}
