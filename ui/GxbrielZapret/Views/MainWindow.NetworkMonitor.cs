namespace GxbrielZapret.Views;

public partial class MainWindow
{
    private void OpenNetworkMonitor(object sender, System.Windows.RoutedEventArgs e)
    {
        var window = new NetworkMonitorWindow { Owner = this };
        window.Show();
    }
}
