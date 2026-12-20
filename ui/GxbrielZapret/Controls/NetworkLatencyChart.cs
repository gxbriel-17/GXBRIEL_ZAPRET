using System.Globalization;
using System.Windows;
using System.Windows.Media;
using GxbrielZapret.Services.Network;

namespace GxbrielZapret.Controls;

internal sealed class NetworkLatencyChart : FrameworkElement
{
    public bool MarkersOnly { get; set; }
    public IReadOnlyList<NetworkLatencySample> Samples { get; set; } = [];
    private readonly Brush icmp = new SolidColorBrush(Color.FromRgb(54, 160, 205));
    private readonly Brush tcp = new SolidColorBrush(Color.FromRgb(74, 177, 110));
    private readonly Brush failure = new SolidColorBrush(Color.FromRgb(222, 113, 70));

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth < 100 || ActualHeight < 70) return;
        var foreground = TryFindResource("FgMutedBrush") as Brush ?? Brushes.Gray;
        var grid = new Pen(foreground, 0.5) { DashStyle = DashStyles.Dot };
        double left = 48, top = 12, width = ActualWidth - 60, height = ActualHeight - 38;
        void Label(string value, double x, double y)
        {
            var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 11, foreground, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point(x, y));
        }
        long max = Math.Max(100, Samples.Where(s => s.LatencyMs.HasValue).Select(s => s.LatencyMs!.Value).DefaultIfEmpty().Max());
        for (int i = 0; i <= 2; i++)
        {
            double y = top + height * i / 2;
            dc.DrawLine(grid, new Point(left, y), new Point(left + width, y));
            Label($"{max * (2 - i) / 2}", 2, y - 7);
        }
        if (Samples.Count == 0) { Label("Нет измерений", left + 8, top + 8); return; }
        var first = Samples.Min(s => s.Timestamp);
        var last = Samples.Max(s => s.Timestamp);
        double seconds = Math.Max(1, (last - first).TotalSeconds);
        Label(first.ToLocalTime().ToString("HH:mm:ss"), left, top + height + 5);
        Label(last.ToLocalTime().ToString("HH:mm:ss"), Math.Max(left + 65, left + width - 58), top + height + 5);
        foreach (var group in Samples.GroupBy(s => s.Source))
        {
            Brush color = group.Key == LatencySource.Icmp ? icmp : tcp;
            var pen = new Pen(color, 1.5);
            Point? previous = null;
            foreach (var sample in group.OrderBy(s => s.Timestamp))
            {
                double x = left + width * (sample.Timestamp - first).TotalSeconds / seconds;
                if (sample.LatencyMs is not { } ms)
                {
                    dc.DrawLine(new Pen(failure, 1.2), new Point(x, top), new Point(x, top + height));
                    previous = null;
                    continue;
                }
                var point = new Point(x, top + height * (1 - (double)ms / max));
                if (!MarkersOnly && previous is { } p) dc.DrawLine(pen, p, point);
                dc.DrawEllipse(color, null, point, sample.IsSpike ? 3.5 : 2, sample.IsSpike ? 3.5 : 2);
                previous = point;
            }
        }
    }
}
