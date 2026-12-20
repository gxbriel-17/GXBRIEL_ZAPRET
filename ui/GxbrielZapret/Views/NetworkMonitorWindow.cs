using System.Diagnostics;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using GxbrielZapret.Services.Network;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using Orientation = System.Windows.Controls.Orientation;

namespace GxbrielZapret.Views;

internal sealed class NetworkMonitorWindow : Window
{
    private readonly TextBox target = new() { MinWidth = 180, Margin = new Thickness(4) };
    private readonly TextBox tcp = new() { IsReadOnly = true, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox route = new() { IsReadOnly = true, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox dns = new() { IsReadOnly = true, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Button start = new() { Content = "Старт", Margin = new Thickness(4) };
    private readonly Button stop = new() { Content = "Стоп", Margin = new Thickness(4), IsEnabled = false };
    private readonly Button dnsCheck = new() { Content = "Проверить DNS vs DoH", Margin = new Thickness(4) };
    private readonly Button export = new() { Content = "Экспорт отчёта", Margin = new Thickness(4) };
    private CancellationTokenSource? session;

    public NetworkMonitorWindow()
    {
        Title = "Сетевой монитор";
        Width = 850; Height = 650;
        var root = new DockPanel { Margin = new Thickness(12) };
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal };
        toolbar.Children.Add(new TextBlock { Text = "IP сервера", VerticalAlignment = VerticalAlignment.Center });
        toolbar.Children.Add(target); toolbar.Children.Add(start); toolbar.Children.Add(stop); toolbar.Children.Add(dnsCheck); toolbar.Children.Add(export);
        DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "TCP IPv4", Content = tcp });
        tabs.Items.Add(new TabItem { Header = "Маршрут ICMP", Content = route });
        tabs.Items.Add(new TabItem { Header = "DNS / DoH", Content = dns });
        root.Children.Add(tabs); Content = root;
        target.Text = DetectTarget() ?? "";
        dns.Text = BuildDnsSnapshot();
        start.Click += async (_, _) => await StartAsync();
        stop.Click += (_, _) => session?.Cancel();
        dnsCheck.Click += async (_, _) => await RunDnsBenchmarkAsync();
        export.Click += (_, _) => ExportReport();
        Closed += (_, _) => session?.Cancel();
        Loaded += async (_, _) => await StartAsync();
    }

    private static string? DetectTarget()
    {
        foreach (string name in new[] { "PathOfExile2", "PathOfExile2Steam", "PathOfExile2_x64" })
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                try
                {
                    string? dir = Path.GetDirectoryName(process.MainModule?.FileName);
                    if (dir != null && PoeInstanceEndpoint.ReadLatest(Path.Combine(dir, "logs", "Client.txt")) is { } endpoint)
                        return endpoint.Address.ToString();
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
        }
        return null;
    }

    private async Task StartAsync()
    {
        if (session != null) return;
        var current = new CancellationTokenSource();
        session = current;
        start.IsEnabled = false; stop.IsEnabled = true; target.IsEnabled = false;
        try
        {
            IPAddress.TryParse(target.Text.Trim(), out var address);
            await Task.WhenAll(WatchTcpAsync(current.Token), WatchRouteAsync(address, current.Token));
        }
        catch (OperationCanceledException) { }
        finally
        {
            session = null; current.Dispose();
            start.IsEnabled = true; stop.IsEnabled = false; target.IsEnabled = true;
        }
    }

    private async Task WatchTcpAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                string snapshot = await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    var rows = TcpConnectionMonitor.Snapshot().OrderBy(r => r.ProcessId).Take(1000).ToArray();
                    var labels = rows.Select(r => r.ProcessId).Distinct().ToDictionary(pid => pid, ProcessLabel);
                    return string.Join(Environment.NewLine, rows.Select(r =>
                        $"{labels[r.ProcessId]}  PID {r.ProcessId}  {r.Local} → {r.Remote}  {r.State}"));
                }, ct);
                ct.ThrowIfCancellationRequested();
                tcp.Text = snapshot;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
            { tcp.Text = ex.Message; }
            await Task.Delay(2000, ct);
        }
    }

    private static string ProcessLabel(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName; }
        catch (ArgumentException) { return "?"; }
        catch (InvalidOperationException) { return "?"; }
        catch (System.ComponentModel.Win32Exception) { return "?"; }
    }

    private async Task WatchRouteAsync(IPAddress? address, CancellationToken ct)
    {
        if (address == null) { route.Text = "Укажите IP экземпляра игры для трассировки."; return; }
        var history = new List<RouteSample>();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            history.AddRange(await RouteMonitor.TraceAsync(address, ct));
            if (history.Count > 900) history.RemoveRange(0, history.Count - 900);
            route.Text = "ICMP, таймауты могут означать фильтрацию.\n" + string.Join(Environment.NewLine,
                history.GroupBy(h => (h.Hop, Address: h.Address?.ToString() ?? "*")).OrderBy(g => g.Key.Hop)
                .Select(g =>
                {
                    var values = g.Where(h => h.LatencyMs.HasValue).Select(h => h.LatencyMs!.Value).ToArray();
                    return $"{g.Key.Hop}: {g.Key.Address} ответы {values.Length}/{g.Count()} " +
                        (values.Length == 0 ? "" : $"ср. {values.Average():F1} макс. {values.Max()} мс");
                }));
            await Task.Delay(1000, ct);
        }
    }

    private static string BuildDnsSnapshot()
    {
        var lines = new List<string> { "Активные DNS-серверы интерфейсов:" };
        try
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up)
                    continue;
                var addrs = nic.GetIPProperties().DnsAddresses.Select(a => a.ToString()).ToArray();
                if (addrs.Length > 0)
                    lines.Add($"- {nic.Name}: {string.Join(", ", addrs)}");
            }
        }
        catch (Exception ex)
        {
            lines.Add($"Ошибка чтения DNS: {ex.Message}");
        }
        return string.Join(Environment.NewLine, lines);
    }

    private async Task RunDnsBenchmarkAsync()
    {
        dnsCheck.IsEnabled = false;
        try
        {
            string probeDomain = !string.IsNullOrWhiteSpace(target.Text) && !IPAddress.TryParse(target.Text.Trim(), out _)
                ? target.Text.Trim()
                : "sto.login.pathofexile2.com";
            dns.Text = BuildDnsSnapshot() + Environment.NewLine + Environment.NewLine + $"Проверка DNS vs DoH для {probeDomain}...";
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var results = await NetworkToolsDiagnosticsService.BenchmarkDnsVsDohAsync(probeDomain, cts.Token);
            dns.Text = BuildDnsSnapshot() + Environment.NewLine + Environment.NewLine +
                       $"=== Сравнение DNS vs DoH ({probeDomain}) ===" + Environment.NewLine +
                       NetworkToolsDiagnosticsService.FormatDnsBenchmarkReport(results);
        }
        catch (Exception ex)
        {
            dns.Text = BuildDnsSnapshot() + Environment.NewLine + Environment.NewLine + $"Ошибка DNS-проверки: {ex.Message}";
        }
        finally
        {
            dnsCheck.IsEnabled = true;
        }
    }

    private void ExportReport()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Экспорт обезличенного отчёта",
            Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            FileName = $"gxbriel-zapret-net-{DateTime.Now:yyyyMMdd-HHmmss}.txt"
        };
        if (dialog.ShowDialog(this) != true)
            return;

        string raw = string.Join(Environment.NewLine + Environment.NewLine,
            "=== GXBRIEL_ZAPRET Network Report (без секретов; проверьте IP/пути перед публикацией) ===",
            "--- TCP IPv4 ---\n" + tcp.Text,
            "--- Маршрут ICMP ---\n" + route.Text,
            "--- DNS / DoH ---\n" + dns.Text);
        File.WriteAllText(dialog.FileName, NetworkToolStatusMapper.SanitizeReportText(raw));
    }
}
