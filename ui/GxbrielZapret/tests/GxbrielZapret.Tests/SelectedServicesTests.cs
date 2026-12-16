using System.IO;
using GxbrielZapret.Models;
using GxbrielZapret.Services.Engine;
using GxbrielZapret.Services.Infrastructure;
using GxbrielZapret.Services.Network;
using GxbrielZapret.ViewModels;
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
    public void Poe2CanBeSelectedAndEnumeratedWithoutChangingLegacyWebScope()
    {
        var selected = SelectedServices.PathOfExile2 | SelectedServices.YouTube;

        Assert.Contains(SelectedServices.PathOfExile2, selected.ToServiceList());
        Assert.Contains(SelectedServices.YouTube, selected.ToServiceList());
        Assert.Equal(AutoScope.YouTube, selected.ToAutoScope());
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    public void ScopeChangesApplyOnlyWhenIdle(bool running, bool recovering, bool operationActive, bool expected) =>
        Assert.Equal(expected, SelectedServicesExt.ShouldApplyScope(running, recovering, operationActive));

    [Fact]
    public void LegacySettingsMigrationKeepsConfiguredServicesVisibleWithoutChangingRuntimeConsent()
    {
        var settings = new AppSettings
        {
            SchemaVersion = 6,
            SelectedServices = SelectedServices.YouTube,
            DesiredTelegramEnabled = true,
            TgProxySecret = "saved-secret",
            LeagueTcp2099Bypass = true,
            FortniteBypass = true,
            DesiredBypassEnabled = true,
        };

        Assert.True(SettingsService.MigrateInMemory(settings));
        Assert.Equal(7, settings.SchemaVersion);
        Assert.True(settings.ServiceSelectionCompleted);
        Assert.True(settings.SelectedServices.Includes(SelectedServices.YouTube));
        Assert.True(settings.SelectedServices.Includes(SelectedServices.Telegram));
        Assert.True(settings.SelectedServices.Includes(SelectedServices.LeagueOfLegends));
        Assert.True(settings.SelectedServices.Includes(SelectedServices.Fortnite));
        Assert.False(settings.SelectedServices.Includes(SelectedServices.PathOfExile2));
        Assert.Equal(AutoScope.YouTube, settings.SelectedStrategyScope);
        Assert.True(settings.DesiredTelegramEnabled);
        Assert.True(settings.DesiredBypassEnabled);
    }

    [Fact]
    public void LegacySelectionIsStableAndPoe2RemainsOptIn()
    {
        var settings = new AppSettings { SchemaVersion = 7, SelectedServices = SelectedServicesExt.Default };
        Assert.False(SettingsService.MigrateInMemory(settings));
        Assert.Equal(SelectedServicesExt.Default, settings.SelectedServices);
        settings.SelectedServices |= SelectedServices.PathOfExile2;
        Assert.True(settings.SelectedServices.Includes(SelectedServices.PathOfExile2));
    }

    [Fact]
    public void ChangingSimpleSelectionWhileEngineRunsKeepsTheActiveScopeUntilNextRun()
    {
        string? previous = Environment.GetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT");
        string root = Path.Combine(Path.GetTempPath(), "gx-selected-services-running-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", root);
        var vm = new MainViewModel();
        try
        {
            vm.Settings.SelectedServices = SelectedServicesExt.Default;
            vm.Settings.ServiceSelectionCompleted = true;
            vm.IsServiceChooserOpen = false;
            vm.IsSimpleMode = true;
            vm.SelectedAutoScope = AutoScope.Both;
            vm.SetSimulatedStateForHarness(EngineState.Running);

            vm.ServiceDiscordSelected = false;

            Assert.Equal(SelectedServices.YouTube, vm.Settings.SelectedServices);
            Assert.Equal(AutoScope.Both, vm.ActiveAutoScope);
            Assert.Equal(AutoScope.YouTube, vm.Settings.SelectedServices.ToAutoScope());

            vm.SetSimulatedStateForHarness(EngineState.Stopped);
            vm.ServiceTelegramSelected = true;
            Assert.Equal(AutoScope.YouTube, vm.ActiveAutoScope);
        }
        finally
        {
            vm.Shutdown();
            Environment.SetEnvironmentVariable("GXBRIEL_ZAPRET_APPDATA_ROOT", previous);
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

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
