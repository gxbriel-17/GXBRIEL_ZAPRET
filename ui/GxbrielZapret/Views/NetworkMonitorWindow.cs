using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GxbrielZapret.Services.Network;
using GxbrielZapret.Controls;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using Orientation = System.Windows.Controls.Orientation;

namespace GxbrielZapret.Views;

internal sealed record RouteObservation(DateTimeOffset TimestampUtc, int Hop, string Status, long? LatencyMs);

internal sealed record MonitorDisplayRow(string Process, int Pid, string Protocol, string Local, string Remote, string State, string FirstSeen);

internal sealed class NetworkMonitorWindow : Window
{
    private readonly TextBox target = new() { MinWidth = 180, Margin = new Thickness(4) };
    private readonly TextBox filter = new() { MinWidth = 180, Margin = new Thickness(4) };
    private readonly TextBox route = new() { IsReadOnly = true, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly DataGrid grid = new() { IsReadOnly = true, AutoGenerateColumns = true, CanUserAddRows = false };
    private readonly TextBlock status = new() { Margin = new Thickness(4) };
    private readonly Button start = new() { Content = "Старт", Margin = new Thickness(4) };
    private readonly Button stop = new() { Content = "Стоп", Margin = new Thickness(4), IsEnabled = false };
    private readonly TabControl tabs = new();
    private readonly CheckBox tcpEnabled = new() { Content = "Проверять TCP", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0) };
    private readonly TextBox tcpPort = new() { Text = "443", Width = 74, Margin = new Thickness(4), ToolTip = "Порт TCP целевого IP" };
    private readonly NetworkLatencyHistory latency = new();
    private readonly CheckBox showIcmp = new() { Content = "ICMP", IsChecked = true, Margin = new Thickness(4) };
    private readonly CheckBox showTcp = new() { Content = "TCP", IsChecked = true, Margin = new Thickness(4) };
    private readonly CheckBox showErrors = new() { Content = "Ошибки", IsChecked = true, Margin = new Thickness(4) };
    private readonly CheckBox spikesOnly = new() { Content = "Только скачки", Margin = new Thickness(4) };
    private readonly NetworkLatencyChart chart = new() { Height = 145, Margin = new Thickness(4) };
    private readonly TextBlock latencyStatus = new() { Text = "Задержка до цели · ICMP / TCP", Margin = new Thickness(4), TextWrapping = TextWrapping.Wrap };
    private readonly Action<bool, int>? onResult;
    private CancellationTokenSource? session;
    private CancellationTokenSource? dnsSession;
    private IReadOnlyList<DnsProbeResult> dnsResults = [];
    private List<MonitorDisplayRow> latest = [];
    private readonly Dictionary<ConnectionEndpoint, DateTime> firstSeen = new();
    private IReadOnlyList<RouteSample> latestRoute = [];
    private readonly List<RouteObservation> routeHistory = [];
    private int? activeTcpPort;
    private bool hasTarget;

    public NetworkMonitorWindow(bool routeFirst = false, Action<bool, int>? onResult = null)
    {
        this.onResult = onResult;
        Title = "Сетевой монитор";
        Width = 950; Height = 620; MinWidth = 600; MinHeight = 380;
        SetResourceReference(BackgroundProperty, "CanvasBgBrush");
        SetResourceReference(ForegroundProperty, "FgBrush");
        grid.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        grid.SetResourceReference(ForegroundProperty, "FgBrush");
        grid.SetResourceReference(BorderBrushProperty, "BorderBrush2");
        var root = new DockPanel { Margin = new Thickness(12) };
        var toolbar = new WrapPanel();
        toolbar.Children.Add(new TextBlock { Text = "IP для маршрута", VerticalAlignment = VerticalAlignment.Center });
        toolbar.Children.Add(target); toolbar.Children.Add(tcpEnabled); toolbar.Children.Add(tcpPort);
        toolbar.Children.Add(start); toolbar.Children.Add(stop);
        var export = new Button { Content = "Экспорт отчёта", Margin = new Thickness(4) };
        toolbar.Children.Add(export);
        DockPanel.SetDock(toolbar, Dock.Top); root.Children.Add(toolbar);
        var info = new StackPanel();
        info.Children.Add(new TextBlock { Text = "TCP: соединения; UDP: локальные привязки без удалённого адреса. Часть процессов может быть недоступна.", TextWrapping = TextWrapping.Wrap });
        info.Children.Add(status);
        DockPanel.SetDock(info, Dock.Bottom); root.Children.Add(info);
        var connections = new DockPanel();
        var filterRow = new StackPanel { Orientation = Orientation.Horizontal };
        filterRow.Children.Add(new TextBlock { Text = "Фильтр", VerticalAlignment = VerticalAlignment.Center });
        filterRow.Children.Add(filter);
        DockPanel.SetDock(filterRow, Dock.Top); connections.Children.Add(filterRow);
        connections.Children.Add(grid);
        tabs.Items.Add(new TabItem { Header = "Соединения", Content = connections });
        var routePanel = new DockPanel();
        var graphPanel = new StackPanel();
        graphPanel.Children.Add(new TextBlock { Text = "Задержка, мс · голубой — ICMP, зелёный — TCP, оранжевый — ошибка", TextWrapping = TextWrapping.Wrap });
        var graphFilters = new WrapPanel();
        foreach (var checkbox in new[] { showIcmp, showTcp, showErrors, spikesOnly })
        {
            checkbox.SetResourceReference(ForegroundProperty, "FgBrush");
            checkbox.Checked += (_, _) => UpdateChart();
            checkbox.Unchecked += (_, _) => UpdateChart();
            graphFilters.Children.Add(checkbox);
        }
        graphPanel.Children.Add(graphFilters);
        graphPanel.Children.Add(chart);
        graphPanel.Children.Add(latencyStatus);
        DockPanel.SetDock(graphPanel, Dock.Top); routePanel.Children.Add(graphPanel);
        routePanel.Children.Add(route);
        tabs.Items.Add(new TabItem { Header = "Маршрут и задержка", Content = routePanel });
        var dnsPanel = new DockPanel { Margin = new Thickness(6) };
        var dnsBar = new WrapPanel();
        var dnsHost = new TextBox { Text = "example.com", MinWidth = 180, Margin = new Thickness(4) };
        var dnsStart = new Button { Content = "Проверить DNS / DoH", Margin = new Thickness(4) };
        var dnsStop = new Button { Content = "Отмена", Margin = new Thickness(4), IsEnabled = false };
        var dnsText = new TextBox { IsReadOnly = true, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        dnsBar.Children.Add(dnsHost); dnsBar.Children.Add(dnsStart); dnsBar.Children.Add(dnsStop);
        DockPanel.SetDock(dnsBar, Dock.Top); dnsPanel.Children.Add(dnsBar); dnsPanel.Children.Add(dnsText);
        tabs.Items.Add(new TabItem { Header = "DNS / DoH", Content = dnsPanel });
        dnsStart.Click += async (_, _) =>
        {
            string host = dnsHost.Text.Trim();
            if (!NetworkToolsDiagnosticsService.IsValidHost(host)) { dnsText.Text = "Введите домен без протокола и пути."; return; }
            using var current = new CancellationTokenSource();
            dnsSession = current;
            dnsStart.IsEnabled = false; dnsStop.IsEnabled = true; dnsHost.IsReadOnly = true;
            dnsText.Text = "Проверка DNS / DoH…";
            try
            {
                dnsResults = await NetworkToolsDiagnosticsService.BenchmarkDnsVsDohAsync(host, current.Token);
                dnsText.Text = NetworkToolsDiagnosticsService.FormatDnsBenchmarkReport(dnsResults);
            }
            catch (OperationCanceledException) { dnsText.Text = "Отменено"; }
            catch (Exception ex) { dnsText.Text = "Ошибка: " + ex.GetType().Name; }
            finally { dnsSession = null; dnsStart.IsEnabled = true; dnsStop.IsEnabled = false; dnsHost.IsReadOnly = false; }
        };
        dnsStop.Click += (_, _) => dnsSession?.Cancel();
        tabs.SetResourceReference(StyleProperty, "SubTabs");
        foreach (TabItem tab in tabs.Items) tab.SetResourceReference(StyleProperty, "SubTabItem");
        foreach (var button in new[] { start, stop, export, dnsStart, dnsStop })
            button.SetResourceReference(StyleProperty, "GhostButton");
        tcpEnabled.SetResourceReference(ForegroundProperty, "FgBrush");
        tabs.SelectedIndex = routeFirst ? 1 : 0;
        root.Children.Add(tabs); Content = root;
        target.Text = DetectTarget() ?? "";
        filter.TextChanged += (_, _) => ApplyFilter();
        start.Click += async (_, _) => await StartAsync();
        stop.Click += (_, _) => session?.Cancel();
        export.Click += (_, _) => Export();
        Closed += (_, _) => { session?.Cancel(); dnsSession?.Cancel(); };
    }

    // Screenshot harness only. No network requests are made and the values are illustrative.
    internal void SetRoutePreviewForHarness()
    {
        var now = DateTimeOffset.UtcNow;
        for (int i = 0; i < 24; i++)
        {
            var time = now.AddSeconds((i - 24) * 2);
            latency.Add(new(time, LatencySource.Icmp, i == 9 ? null : i == 15 ? 520 : 28 + i % 5 * 3,
                i == 9 ? "TimedOut" : "Success"));
            latency.Add(new(time, LatencySource.TcpConnect, 42 + i % 4 * 5, "Connected"));
        }
        UpdateChart();
        latencyStatus.Text = "Пример данных · ICMP: 34 мс · TCP: 52 мс";
        route.Text = "Пример трассировки\n1: 192.0.2.1 · ответы 24/24 · ср. 2 мс\n2: * · ответы 0/24\n3: 192.0.2.3 · ответы 24/24 · ср. 34 мс";
        target.Text = "192.0.2.3";
        status.Text = "Предпросмотр интерфейса";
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
        string input = target.Text.Trim();
        IPAddress.TryParse(input, out var address);
        if (input.Length > 0 && address == null) { status.Text = "Введите корректный IP-адрес."; return; }
        int port = 0;
        if (tcpEnabled.IsChecked == true && (address == null || !int.TryParse(tcpPort.Text, out port) || port is < 1 or > 65535))
        { status.Text = "Для TCP укажите IP и порт от 1 до 65535."; return; }
        activeTcpPort = port > 0 ? port : null;
        hasTarget = address != null;
        using var current = new CancellationTokenSource();
        session = current;
        start.IsEnabled = false; stop.IsEnabled = true; target.IsEnabled = false;
        tcpEnabled.IsEnabled = false; tcpPort.IsEnabled = false;
        firstSeen.Clear(); latency.Clear(); latestRoute = []; routeHistory.Clear();
        chart.Samples = []; chart.InvalidateVisual();
        try
        {
            await Task.WhenAll(WatchConnectionsAsync(current.Token), WatchRouteAsync(address, current.Token),
                WatchLatencyAsync(address, port, current.Token));
        }
        catch (OperationCanceledException) { status.Text = "Остановлено"; }
        catch (Exception ex) { status.Text = "Ошибка: " + ex.GetType().Name; }
        finally
        {
            session = null;
            start.IsEnabled = true; stop.IsEnabled = false; target.IsEnabled = true;
            tcpEnabled.IsEnabled = true; tcpPort.IsEnabled = true;
        }
    }

    private async Task WatchConnectionsAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var snapshot = await Task.Run(WindowsConnectionSnapshot.Read, ct);
                var endpoints = snapshot.Rows;
                ct.ThrowIfCancellationRequested();
                var now = DateTime.Now;
                var current = endpoints.ToHashSet();
                foreach (var old in firstSeen.Keys.Where(k => !current.Contains(k)).ToArray()) firstSeen.Remove(old);
                var names = endpoints.Select(r => r.ProcessId).Distinct().ToDictionary(pid => pid, ProcessLabel);
                latest = endpoints.OrderBy(r => names[r.ProcessId]).ThenBy(r => r.Protocol).Select(r =>
                {
                    if (!firstSeen.TryGetValue(r, out var seen)) firstSeen[r] = seen = now;
                    return new MonitorDisplayRow(names[r.ProcessId], r.ProcessId, r.Protocol, r.Local, r.Remote, r.State, seen.ToString("HH:mm:ss"));
                }).ToList();
                ApplyFilter();
                status.Text = $"{now:HH:mm:ss} · соединений и привязок: {latest.Count}";
                if (snapshot.Warnings.Count > 0) status.Text += " · " + string.Join("; ", snapshot.Warnings);
                onResult?.Invoke(false, endpoints.Count == 0 && snapshot.Warnings.Count > 0 ? -1 : latest.Count);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
            { status.Text = "Не удалось прочитать таблицу соединений: " + ex.Message; }
            await Task.Delay(2000, ct);
        }
    }

    private void ApplyFilter()
    {
        string q = filter.Text.Trim();
        grid.ItemsSource = latest.Where(r => q.Length == 0 ||
            $"{r.Process} {r.Pid} {r.Protocol} {r.Local} {r.Remote} {r.State}".Contains(q, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private static string ProcessLabel(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return "?"; }
    }

    private void UpdateChart()
    {
        chart.MarkersOnly = spikesOnly.IsChecked == true;
        chart.Samples = latency.Samples.Where(s =>
            (s.Source == LatencySource.Icmp ? showIcmp.IsChecked == true : showTcp.IsChecked == true) &&
            (s.LatencyMs == null ? showErrors.IsChecked == true : !chart.MarkersOnly || s.IsSpike)).ToArray();
        chart.InvalidateVisual();
    }

    private async Task WatchLatencyAsync(IPAddress? address, int port, CancellationToken ct)
    {
        if (address == null) return;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var icmp = NetworkLatencyProbe.IcmpAsync(address, ct);
            var tcp = port > 0 ? NetworkLatencyProbe.TcpAsync(address, port, ct) : null;
            if (tcp != null) await Task.WhenAll(icmp, tcp);
            var sample = await icmp;
            latency.Add(sample);
            NetworkLatencySample? tcpSample = null;
            if (tcp != null) { tcpSample = await tcp; latency.Add(tcpSample); }
            UpdateChart();
            static string Describe(NetworkLatencySample s) => s.LatencyMs is { } ms ? $"{ms} мс" : s.Status;
            latencyStatus.Text = $"{DateTime.Now:HH:mm:ss} · ICMP: {Describe(sample)}" +
                (tcpSample == null ? "" : $" · TCP: {Describe(tcpSample)}") + " · Размер истории: " + latency.Samples.Count;
            await Task.Delay(2000, ct);
        }
    }

    private async Task WatchRouteAsync(IPAddress? address, CancellationToken ct)
    {
        if (address == null) { route.Text = "Укажите IP для трассировки и нажмите Старт."; return; }
        var history = new List<RouteSample>();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { latestRoute = await RouteMonitor.TraceAsync(address, ct); }
            catch (Exception ex) when (ex is System.Net.NetworkInformation.PingException or System.Net.Sockets.SocketException or InvalidOperationException)
            {
                route.Text = "Не удалось выполнить трассировку: " + ex.GetType().Name;
                await Task.Delay(3000, ct);
                continue;
            }
            var timestamp = DateTimeOffset.UtcNow;
            routeHistory.AddRange(latestRoute.Select(r => new RouteObservation(timestamp, r.Hop, r.Status.ToString(), r.LatencyMs)));
            if (routeHistory.Count > 900) routeHistory.RemoveRange(0, routeHistory.Count - 900);
            history.AddRange(latestRoute);
            if (history.Count > 900) history.RemoveRange(0, history.Count - 900);
            route.Text = $"Трассировка {DateTime.Now:HH:mm:ss} · ICMP: таймауты могут означать фильтрацию.\n" + string.Join(Environment.NewLine,
                history.GroupBy(h => (h.Hop, Address: h.Address?.ToString() ?? "*")).OrderBy(g => g.Key.Hop)
                .Select(g =>
                {
                    var values = g.Where(h => h.LatencyMs.HasValue).Select(h => h.LatencyMs!.Value).ToArray();
                    return $"{g.Key.Hop}: {g.Key.Address} · ответы {values.Length}/{g.Count()} " +
                        (values.Length == 0 ? "" : $"ср. {values.Average():F1} макс. {values.Max()} мс");
                }));
            onResult?.Invoke(true, latestRoute.Count(r => r.LatencyMs.HasValue));
            await Task.Delay(1000, ct);
        }
    }

    private void Export()
    {
        if (MessageBox.Show("Отчёт содержит только числа и состояния. Адреса и имена процессов исключены. Продолжить?",
            "Экспорт отчёта", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "network-report.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var report = new { TimestampUtc = DateTime.UtcNow, TargetProvided = hasTarget, TcpPort = activeTcpPort, Connections = latest.GroupBy(r => (r.Protocol, r.State))
                .Select(g => new { g.Key.Protocol, g.Key.State, Count = g.Count() }),
                Route = routeHistory.ToArray(),
                Latency = latency.Samples.Select(s => new { TimestampUtc = s.Timestamp, Source = s.Source.ToString(), s.LatencyMs, s.Status, s.IsSpike }),
                Dns = dnsResults.Select(r => new { r.ResolverName, r.LatencyMs, r.Succeeded }) };
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            status.Text = "Отчёт сохранён";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status.Text = "Ошибка экспорта: " + ex.Message; }
    }
}
