using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using GxbrielZapret.Localization;
using GxbrielZapret.Services.Platform;

namespace GxbrielZapret.Views;

/// <summary>
/// App-styled advisory listing what in the environment can stop the bypass from working
/// (see <see cref="ConflictScanService"/>). Every row carries the fix, not just the diagnosis.
/// Shown automatically at startup when conflicts are found, and on demand from
/// Настройки → «Проверить окружение» — where it also renders the all-clear state.
/// Purely informational — it never blocks the launch.
/// </summary>
public partial class ConflictDialog : Window
{
    private IReadOnlyList<EnvFinding> _items;

    private ConflictDialog(IReadOnlyList<EnvFinding> items)
    {
        InitializeComponent();
        SetFindings(items);
    }

    /// <summary>
    /// Harness hook: build the dialog WITHOUT showing it modally, so the screenshot harness can render
    /// it (App.xaml.cs <c>--screenshot</c>). A styling bug in here is invisible in the tab screenshots,
    /// which is exactly how the unreadable "Что делать" line shipped once — hence this.
    /// </summary>
    internal static Window CreateForHarness(IReadOnlyList<EnvFinding> items) => new ConflictDialog(items);

    /// <summary>Startup advisories are modeless so recovery can initialize without user input.</summary>
    public static void Show(IReadOnlyList<EnvFinding> items, bool modal = true)
    {
        var owner = Application.Current?.MainWindow;
        var dlg = new ConflictDialog(items);
        if (owner is not null && owner.IsLoaded) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (modal) dlg.ShowDialog();
        else dlg.Show();
    }

    private void OnOk(object sender, RoutedEventArgs e) => Close();

    private void SetFindings(IReadOnlyList<EnvFinding> findings)
    {
        _items = findings;
        if (findings.Count == 0)
        {
            HeadText.Text = Loc.T("Всё в порядке");
            SubText.Text = Loc.T("Проверка не нашла в системе ничего, что мешало бы обходу.");
            List.ItemsSource = new[]
            {
                new EnvFinding(EnvSeverity.Ok, Loc.T("Помех не найдено"),
                    Loc.T("Конфликтующих программ и VPN-туннелей не видно, движок на месте. Если обход всё " +
                    "равно не работает — причина в стратегии, а не в окружении: попробуйте «Подобрать " +
                    "стратегию» на главной странице."), "")
            };
        }
        else
        {
            HeadText.Text = findings.Any(f => f.Severity == EnvSeverity.Conflict)
                ? Loc.T("Проверка окружения")
                : Loc.T("Есть замечания");
            SubText.Text = Loc.T("Вот что может помешать обходу. У каждого пункта — что это значит и что с этим делать.");
            List.ItemsSource = findings;
        }

        bool hasDpiConflicts = findings.Any(i => string.Equals(i.FixKey, "dpi", StringComparison.OrdinalIgnoreCase));
        bool hasVpnConflicts = findings.Any(i => string.Equals(i.FixKey, "vpn", StringComparison.OrdinalIgnoreCase));
        bool hasNetworkConflicts = findings.Any(i =>
            string.Equals(i.FixKey, "vpn", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(i.FixKey, "adapter", StringComparison.OrdinalIgnoreCase));
        FixButton.Content = (hasDpiConflicts, hasVpnConflicts) switch
        {
            (true, true) => Loc.T("Закрыть обходы и VPN"),
            (false, true) => Loc.T("Закрыть найденный VPN"),
            _ => Loc.T("Закрыть найденные обходы")
        };
        FixButton.IsEnabled = true;
        FixButton.Visibility = hasDpiConflicts || hasVpnConflicts ? Visibility.Visible : Visibility.Collapsed;
        NetworkSettingsButton.Visibility = hasNetworkConflicts ? Visibility.Visible : Visibility.Collapsed;
        RescanButton.Visibility = findings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RescanButton.Content = Loc.T("Проверить ещё раз");
        RescanButton.IsEnabled = true;
    }

    private List<EnvFinding> ScanCurrentConflicts()
    {
        var findings = ConflictScanService.ScanConflicts();
        // The startup scan deliberately omits engine state. Preserve engine findings from the manual
        // check while refreshing only the live processes and network adapters.
        findings.AddRange(_items.Where(f => f.FixKey.StartsWith("engine:", StringComparison.OrdinalIgnoreCase)));
        return findings;
    }

    private async void OnRescan(object sender, RoutedEventArgs e)
    {
        RescanButton.IsEnabled = false;
        RescanButton.Content = Loc.T("Проверяем…");
        var findings = await Task.Run(ScanCurrentConflicts);
        SetFindings(findings);
    }

    private void OnOpenNetworkConnections(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("control.exe", "ncpa.cpl") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, Loc.T("Не удалось открыть список сетевых подключений: {0}", ex.Message),
                Loc.T("Сетевые подключения"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnFix(object sender, RoutedEventArgs e)
    {
        bool hasDpi = _items.Any(i => string.Equals(i.FixKey, "dpi", StringComparison.OrdinalIgnoreCase));
        bool hasVpn = _items.Any(i => string.Equals(i.FixKey, "vpn", StringComparison.OrdinalIgnoreCase));
        string found = string.Join(Environment.NewLine, _items
            .Where(i => string.Equals(i.FixKey, "dpi", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(i.FixKey, "vpn", StringComparison.OrdinalIgnoreCase))
            .Select(i => "• " + i.Title));
        if (MessageBox.Show(this,
                Loc.T("Будут закрыты обнаруженные сторонние DPI-обходы и VPN-клиенты. Это может прервать соединение и привести к потере несохранённой работы. GXBRIEL_ZAPRET останется запущен. Продолжить?") +
                Environment.NewLine + Environment.NewLine + found,
                Loc.T("Закрыть конфликтующие обходы"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        FixButton.IsEnabled = false;
        FixButton.Content = Loc.T("Закрываем…");
        int stopped = await Task.Run(() =>
            (hasDpi ? ConflictScanService.StopConflictingDpiTools() : 0) +
            (hasVpn ? ConflictScanService.StopConflictingVpnApps() : 0));
        var remaining = await Task.Run(ScanCurrentConflicts);

        if (remaining.Any(i => i.FixKey is "dpi" or "vpn"))
        {
            SetFindings(remaining);
            HeadText.Text = Loc.T("Остались конфликты");
            SubText.Text = stopped > 0
                ? Loc.T("Часть процессов закрыта, но некоторые конфликты ещё активны. Возможно, автозапуск сразу вернул их.")
                : Loc.T("Не удалось закрыть найденные конфликты. Запустите приложение от имени администратора или закройте их через трей.");
            FixButton.Content = Loc.T("Повторить закрытие");
            return;
        }

        SetFindings(remaining);
        if (remaining.Count > 0)
        {
            HeadText.Text = Loc.T("Сторонние обходы остановлены");
            SubText.Text = Loc.T("Проверьте оставшиеся рекомендации ниже. VPN и сетевые адаптеры не отключались автоматически.");
        }
        else
        {
            HeadText.Text = Loc.T("Конфликты закрыты");
            SubText.Text = stopped > 0
                ? Loc.T("Сторонние DPI-обходы остановлены. Теперь можно включать GXBRIEL_ZAPRET.")
                : Loc.T("Активных сторонних DPI-обходов больше не видно.");
        }
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
