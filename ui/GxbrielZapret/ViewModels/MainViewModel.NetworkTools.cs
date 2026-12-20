using System.Collections.ObjectModel;
using GxbrielZapret.Localization;
using GxbrielZapret.Models;
using GxbrielZapret.Mvvm;
using GxbrielZapret.Services.Network;

namespace GxbrielZapret.ViewModels;

public sealed partial class MainViewModel
{
    internal const int NetworkToolsTabIndex = 7;
    public RelayCommand GoToNetworkToolsCommand => _goToNetworkTools ??= new(_ => SelectedTabIndex = NetworkToolsTabIndex);
    private RelayCommand? _goToNetworkTools;
    public RelayCommand CompareDnsCommand => _compareDns ??= new(async _ => await CompareDnsAsync());
    private RelayCommand? _compareDns;
    public RelayCommand CancelDnsCommand => _cancelDns ??= new(_ => _dnsCancellation?.Cancel());
    private RelayCommand? _cancelDns;
    private CancellationTokenSource? _dnsCancellation;
    private string _dnsHost = "example.com";
    public string DnsHost { get => _dnsHost; set => SetField(ref _dnsHost, value); }
    private string _dnsToolStatus = Loc.T("Не проверено");
    public string DnsToolStatus { get => _dnsToolStatus; private set => SetField(ref _dnsToolStatus, value); }
    private string _monitorToolStatus = Loc.T("Не проверено");
    public string MonitorToolStatus { get => _monitorToolStatus; private set => SetField(ref _monitorToolStatus, value); }
    private string _routeToolStatus = Loc.T("Не проверено");
    public string RouteToolStatus { get => _routeToolStatus; private set => SetField(ref _routeToolStatus, value); }
    private bool _dnsRunning;
    public bool DnsRunning { get => _dnsRunning; private set => SetField(ref _dnsRunning, value); }
    public ObservableCollection<string> DnsResults { get; } = new();
    private bool _useExampleDnsForScreenshot;
    internal bool UseExampleDnsForScreenshot
    {
        get => _useExampleDnsForScreenshot;
        set { _useExampleDnsForScreenshot = value; OnPropertyChanged(nameof(ConfiguredDnsText)); }
    }
    public string ConfiguredDnsText
    {
        get
        {
            try
            {
                if (UseExampleDnsForScreenshot) return "192.0.2.53";
                var servers = NetworkToolsDiagnosticsService.ConfiguredServers();
                return servers.Length == 0 ? Loc.T("DNS не обнаружен") : string.Join(", ", servers);
            }
            catch (System.Net.NetworkInformation.NetworkInformationException) { return Loc.T("DNS недоступен"); }
        }
    }

    private async Task CompareDnsAsync()
    {
        if (_dnsCancellation != null) return;
        string host = DnsHost.Trim();
        if (!NetworkToolsDiagnosticsService.IsValidHost(host))
        {
            DnsToolStatus = Loc.T("Введите доменное имя без протокола и пути");
            return;
        }
        using var cts = new CancellationTokenSource();
        _dnsCancellation = cts;
        DnsRunning = true;
        DnsResults.Clear();
        DnsToolStatus = Loc.T("Проверяется");
        try
        {
            var results = await NetworkToolsDiagnosticsService.BenchmarkDnsVsDohAsync(host, cts.Token);
            foreach (var result in results)
                DnsResults.Add(result.Succeeded
                    ? $"{result.ResolverName}: {result.LatencyMs} мс · {result.Addresses.Count} IP"
                    : $"{result.ResolverName}: {result.Error}");
            DnsToolStatus = $"{DateTime.Now:HH:mm} · {results.Count(r => r.Succeeded)}/{results.Count} " + Loc.T("ответов");
            OnPropertyChanged(nameof(ConfiguredDnsText));
        }
        catch (OperationCanceledException) { DnsToolStatus = Loc.T("Отменено"); }
        catch (Exception ex) { DnsToolStatus = Loc.T("Ошибка") + ": " + ex.GetType().Name; }
        finally { _dnsCancellation = null; DnsRunning = false; }
    }

    internal void RecordNetworkToolResult(bool route, int count)
    {
        string status = $"{DateTime.Now:HH:mm} · " + (count < 0 ? Loc.T("Ошибка") : count > 0 ? Loc.T("Получено: {0}", count) : Loc.T("Недостаточно данных"));
        if (route) RouteToolStatus = status;
        else MonitorToolStatus = status;
    }
}

