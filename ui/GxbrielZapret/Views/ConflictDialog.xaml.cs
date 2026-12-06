using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GxbrielZapret.Localization;
using GxbrielZapret.Services.Platform;

namespace GxbrielZapret.Views;

/// <summary>Read-only environment scan with an explicit, per-process graceful close action.</summary>
public partial class ConflictDialog : Window
{
    private IReadOnlyList<EnvFinding> _items = Array.Empty<EnvFinding>();

    private ConflictDialog(IReadOnlyList<EnvFinding> items)
    {
        InitializeComponent();
        SetFindings(items);
    }

    internal static Window CreateForHarness(IReadOnlyList<EnvFinding> items) => new ConflictDialog(items);

    public static void Show(IReadOnlyList<EnvFinding> items, bool modal = true)
    {
        var owner = Application.Current?.MainWindow;
        var dlg = new ConflictDialog(items);
        if (owner is not null && owner.IsLoaded) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (modal) dlg.ShowDialog();
        else dlg.Show();
    }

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
                ? Loc.T("Проверка окружения") : Loc.T("Есть замечания");
            SubText.Text = Loc.T("Выберите один найденный процесс, чтобы запросить его обычное закрытие. Службы и драйверы не меняются.");
            List.ItemsSource = findings;
        }

        List.SelectedItem = null;
        FixButton.Content = Loc.T("Закрыть выбранную программу");
        FixButton.IsEnabled = false;
        FixButton.Visibility = findings.Any(i => i.FixKey == "dpi") ? Visibility.Visible : Visibility.Collapsed;
        NetworkSettingsButton.Visibility = findings.Any(i => i.FixKey is "vpn" or "adapter")
            ? Visibility.Visible : Visibility.Collapsed;
        ServicesButton.Visibility = findings.Any(i => i.FixKey == "dpi-service")
            ? Visibility.Visible : Visibility.Collapsed;
        InstalledAppsButton.Visibility = findings.Any(i => i.FixKey.StartsWith("dpi", StringComparison.OrdinalIgnoreCase))
            ? Visibility.Visible : Visibility.Collapsed;
        RescanButton.Visibility = findings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RescanButton.Content = Loc.T("Проверить ещё раз");
        RescanButton.IsEnabled = true;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        FixButton.IsEnabled = List.SelectedItem is EnvFinding
        {
            FixKey: "dpi", ProcessId: not null, ExecutablePath: not null, ProcessStartTimeUtcTicks: not null
        };
    }

    private List<EnvFinding> ScanCurrentConflicts()
    {
        var findings = ConflictScanService.ScanConflicts();
        findings.AddRange(_items.Where(f => f.FixKey.StartsWith("engine:", StringComparison.OrdinalIgnoreCase)));
        return findings;
    }

    private async void OnRescan(object sender, RoutedEventArgs e)
    {
        RescanButton.IsEnabled = false;
        RescanButton.Content = Loc.T("Проверяем…");
        SetFindings(await Task.Run(ScanCurrentConflicts));
    }

    private void OnOpenNetworkConnections(object sender, RoutedEventArgs e) =>
        OpenSystemTool("control.exe", "ncpa.cpl", Loc.T("Сетевые подключения"));

    private void OnOpenServices(object sender, RoutedEventArgs e) =>
        OpenSystemTool("services.msc", "", Loc.T("Службы Windows"));

    private void OnOpenInstalledApps(object sender, RoutedEventArgs e) =>
        OpenSystemTool("ms-settings:appsfeatures", "", Loc.T("Установленные приложения Windows"));

    private void OpenSystemTool(string fileName, string arguments, string title)
    {
        try { Process.Start(new ProcessStartInfo(fileName, arguments) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            MessageBox.Show(this, Loc.T("Не удалось открыть: {0}", ex.Message), title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnFix(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not EnvFinding { FixKey: "dpi", ProcessId: int processId,
                ExecutablePath: string executablePath, ProcessStartTimeUtcTicks: long startTicks } selected)
            return;

        string prompt = Loc.T("Программа запросит обычное закрытие только выбранного процесса. Если он не закроется сам, приложение не будет принудительно завершать его. Продолжить?") +
            Environment.NewLine + Environment.NewLine + $"{selected.Title}{Environment.NewLine}PID: {processId}{Environment.NewLine}{executablePath}";
        if (MessageBox.Show(this, prompt, Loc.T("Закрыть выбранную программу"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        FixButton.IsEnabled = false;
        FixButton.Content = Loc.T("Закрываем…");
        ConflictProcessCloseResult result = await Task.Run(() =>
            ConflictScanService.TryCloseConflictingProcess(processId, executablePath, startTicks));
        var remaining = await Task.Run(ScanCurrentConflicts);
        SetFindings(remaining);

        SubText.Text = result switch
        {
            ConflictProcessCloseResult.Closed => Loc.T("Процесс закрылся. Перепроверьте список; связанные службы или драйверы не менялись."),
            ConflictProcessCloseResult.StillRunning => Loc.T("Процесс не закрылся обычным способом. Закройте программу через её окно или значок в трее и проверьте список снова."),
            ConflictProcessCloseResult.ProcessChanged => Loc.T("Идентификатор процесса или путь к файлу изменился. Ничего не закрыто; проверьте список снова."),
            _ => Loc.T("Не удалось запросить закрытие процесса. Закройте программу вручную и проверьте список снова.")
        };
    }

    private void OnOk(object sender, RoutedEventArgs e) => Close();

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
