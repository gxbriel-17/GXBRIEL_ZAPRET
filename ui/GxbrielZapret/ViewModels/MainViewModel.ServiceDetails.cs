using System.Windows;
using GxbrielZapret.Localization;
using GxbrielZapret.Models;
using GxbrielZapret.Mvvm;
using GxbrielZapret.Views;

namespace GxbrielZapret.ViewModels;

public sealed partial class MainViewModel
{
    public RelayCommand OpenServiceDetailsCommand => _openServiceDetails ??= new(OpenServiceDetails);
    private RelayCommand? _openServiceDetails;
    private DateTime _riotCheckedUtc, _fortniteCheckedUtc, _poeCheckedUtc;

    private static string WithCheckTime(string status, DateTime utc) =>
        utc == default ? status : $"{status} · {utc.ToLocalTime():HH:mm}";

    public string YouTubeDashboardResult => WithCheckTime(YouTubeReachabilityText, _healthMonitor.GetSnapshot().YouTubeCheckedUtc);
    public string DiscordDashboardResult => WithCheckTime(DiscordReachabilityText, _healthMonitor.GetSnapshot().DiscordCheckedUtc);
    public string TelegramDashboardResult => WithCheckTime(TelegramServiceDashboardText, LastTelegramDiagnostics == null ? default : _lastTelegramReport?.TimestampUtc ?? default);
    public string PoeDashboardResult => Poe2DashboardStatus;
    public string LeagueDashboardResult => WithCheckTime(LeagueReachabilityText, _riotCheckedUtc);
    public string FortniteDashboardResult => WithCheckTime(FortniteReachabilityText, _fortniteCheckedUtc);

    private void RefreshServiceCheckTimes()
    {
        OnPropertyChanged(nameof(YouTubeDashboardResult));
        OnPropertyChanged(nameof(DiscordDashboardResult));
        OnPropertyChanged(nameof(TelegramDashboardResult));
        OnPropertyChanged(nameof(PoeDashboardResult));
        OnPropertyChanged(nameof(LeagueDashboardResult));
        OnPropertyChanged(nameof(FortniteDashboardResult));
    }

    private void OpenServiceDetails(object? parameter)
    {
        if (parameter is not string name) return;
        var health = _healthMonitor.GetSnapshot();
        ServiceDetails? details = name switch
        {
            "YouTube" => new(name, YouTubeReachabilityText, string.IsNullOrWhiteSpace(health.YouTubeDetails) ? Loc.T("Проверяются HTML, JavaScript и доступ к видео.") : health.YouTubeDetails, health.YouTubeCheckedUtc),
            "Discord" => new(name, DiscordReachabilityText, string.IsNullOrWhiteSpace(health.DiscordDetails) ? Loc.T("Проверяются API и Gateway.") : health.DiscordDetails, health.DiscordCheckedUtc),
            "Telegram" => new(name, TelegramServiceDashboardText, LastTelegramDiagnostics ?? Loc.T("Проверка прокси включает отдельные каналы чата и медиа."), LastTelegramDiagnostics == null ? default : _lastTelegramReport?.TimestampUtc ?? default),
            "PathOfExile2" => new("Path of Exile 2", Poe2DashboardStatus, Loc.T("Измеряется TCP-подключение к найденному инстансу или серверу входа. Подробности и остановка доступны в диагностике."), _poeCheckedUtc),
            "LeagueOfLegends" => new("League of Legends", LeagueReachabilityText, string.IsNullOrWhiteSpace(RiotDiagStatusText) ? Loc.T("Проверяются HTTPS и чат друзей XMPP. Матч проверяется в игре.") : RiotDiagStatusText, _riotCheckedUtc),
            "Fortnite" => new(name, FortniteReachabilityText, string.IsNullOrWhiteSpace(FortniteDiagStatusText) ? Loc.T("Проверяются Epic HTTPS и XMPP. Матч и голос проверяются в игре.") : FortniteDiagStatusText, _fortniteCheckedUtc),
            _ => null
        };
        if (details == null) return;
        bool canRun = !IsAutoRunning && name switch
        {
            "YouTube" or "Discord" => !IsDiagnosing,
            "Telegram" => CheckTelegramProxyCommand.CanExecute(null),
            "PathOfExile2" => RunPoe2DiagnosticsCommand.CanExecute(null),
            "LeagueOfLegends" => RunRiotDiagnosticsCommand.CanExecute(null),
            "Fortnite" => RunFortniteDiagnosticsCommand.CanExecute(null),
            _ => false
        };
        var window = new ServiceDetailsWindow(details, () => RunServiceFromDetails(name), canRun);
        if (Application.Current?.MainWindow is { } owner) window.Owner = owner;
        window.ShowDialog();
    }

    private void RunServiceFromDetails(string name)
    {
        IsSimpleMode = false;
        SelectedTabIndex = 3;
        switch (name)
        {
            case "YouTube": _ = CheckHealthFromDetailsAsync(AutoScope.YouTube); break;
            case "Discord": _ = CheckHealthFromDetailsAsync(AutoScope.Discord); break;
            case "Telegram": CheckTelegramProxyCommand.Execute(null); break;
            case "PathOfExile2": RunPoe2DiagnosticsCommand.Execute(null); break;
            case "LeagueOfLegends": RunRiotDiagnosticsCommand.Execute(null); break;
            case "Fortnite": RunFortniteDiagnosticsCommand.Execute(null); break;
        }
    }

    private async Task CheckHealthFromDetailsAsync(AutoScope scope)
    {
        try { await _healthMonitor.ProbeAllAsync(CancellationToken.None, scope); }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }
}
