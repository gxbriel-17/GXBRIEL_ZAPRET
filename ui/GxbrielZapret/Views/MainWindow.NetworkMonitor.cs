using GxbrielZapret.ViewModels;

namespace GxbrielZapret.Views;

public partial class MainWindow
{
    private void OpenNetworkMonitor(object sender, System.Windows.RoutedEventArgs e) => ShowNetworkMonitor(false);
    private void OpenRouteMonitor(object sender, System.Windows.RoutedEventArgs e) => ShowNetworkMonitor(true);

    private void ShowNetworkMonitor(bool routeFirst)
    {
        var vm = DataContext as MainViewModel;
        var window = new NetworkMonitorWindow(routeFirst, (route, count) => vm?.RecordNetworkToolResult(route, count)) { Owner = this };
        window.Show();
    }
}
