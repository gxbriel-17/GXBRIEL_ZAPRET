using System.Windows;
using System.Windows.Controls;
using GxbrielZapret.Localization;
using GxbrielZapret.ViewModels;

namespace GxbrielZapret.Views;

internal sealed class ServiceDetailsWindow : Window
{
    public ServiceDetailsWindow(ServiceDetails details, Action run, bool canRun)
    {
        Title = details.Title;
        Width = 480; SizeToContent = SizeToContent.Height;
        MinWidth = 360; MaxHeight = 650; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "CanvasBgBrush");
        SetResourceReference(ForegroundProperty, "FgBrush");
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = details.Title, FontSize = 22, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = details.Status, FontSize = 15, Margin = new Thickness(0, 12, 0, 4), TextWrapping = TextWrapping.Wrap });
        var time = details.CheckedUtc == default ? Loc.T("Время проверки неизвестно") :
            Loc.T("Последняя проверка: {0}", details.CheckedUtc.ToLocalTime().ToString("g"));
        panel.Children.Add(new TextBlock { Text = time, Opacity = 0.75, Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(new TextBlock { Text = details.Description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var check = new Button { Content = Loc.T("Проверить"), Padding = new Thickness(14, 6, 14, 6), IsEnabled = canRun };
        var close = new Button { Content = Loc.T("Закрыть"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        check.SetResourceReference(StyleProperty, "GhostButton");
        close.SetResourceReference(StyleProperty, "GhostButton");
        check.Click += (_, _) => { DialogResult = true; run(); };
        buttons.Children.Add(check); buttons.Children.Add(close); panel.Children.Add(buttons);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}

internal sealed record ServiceDetails(string Title, string Status, string Description, DateTime CheckedUtc);
