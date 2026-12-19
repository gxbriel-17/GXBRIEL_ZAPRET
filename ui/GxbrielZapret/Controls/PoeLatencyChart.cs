using System.Windows;
using System.Windows.Media;
using GxbrielZapret.Services.Network;

namespace GxbrielZapret.Controls;

/// <summary>Plots TCP connect observations on their actual time axis. Failures have no latency.</summary>
public sealed class PoeLatencyChart : FrameworkElement
{
    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples), typeof(IReadOnlyList<Poe2ProbeSample>), typeof(PoeLatencyChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ShowFailuresProperty = DependencyProperty.Register(
        nameof(ShowFailures), typeof(bool), typeof(PoeLatencyChart),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SpikesOnlyProperty = DependencyProperty.Register(
        nameof(SpikesOnly), typeof(bool), typeof(PoeLatencyChart),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
        nameof(LineBrush), typeof(Brush), typeof(PoeLatencyChart),
        new FrameworkPropertyMetadata(Brushes.SlateBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty GridBrushProperty = DependencyProperty.Register(
        nameof(GridBrush), typeof(Brush), typeof(PoeLatencyChart),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<Poe2ProbeSample>? Samples { get => (IReadOnlyList<Poe2ProbeSample>?)GetValue(SamplesProperty); set => SetValue(SamplesProperty, value); }
    public bool ShowFailures { get => (bool)GetValue(ShowFailuresProperty); set => SetValue(ShowFailuresProperty, value); }
    public bool SpikesOnly { get => (bool)GetValue(SpikesOnlyProperty); set => SetValue(SpikesOnlyProperty, value); }
    public Brush LineBrush { get => (Brush)GetValue(LineBrushProperty); set => SetValue(LineBrushProperty, value); }
    public Brush GridBrush { get => (Brush)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth < 8 || ActualHeight < 8 || Samples is not { Count: > 0 } samples) return;
        double width = ActualWidth - 6, height = ActualHeight - 6;
        long maximum = Math.Max(500, samples.Where(s => s.Succeeded).Select(s => s.LatencyMs).DefaultIfEmpty(0).Max());
        var grid = new Pen(GridBrush, 0.7);
        var line = new Pen(LineBrush, 1.5);
        var failure = new Pen(Brushes.OrangeRed, 1.5);
        foreach (double fraction in new[] { 0.0, 0.5, 1.0 })
        {
            double y = 3 + height * fraction;
            dc.DrawLine(grid, new Point(3, y), new Point(3 + width, y));
        }
        var start = samples.Min(s => s.Timestamp);
        double seconds = Math.Max(1, (samples.Max(s => s.Timestamp) - start).TotalSeconds);
        Point? previous = null;
        foreach (var sample in samples.OrderBy(s => s.Timestamp))
        {
            double x = 3 + width * (sample.Timestamp - start).TotalSeconds / seconds;
            if (!sample.Succeeded)
            {
                if (ShowFailures) dc.DrawLine(failure, new Point(x, 3), new Point(x, 3 + height));
                previous = null;
                continue;
            }
            var point = new Point(x, 3 + height * (1 - Math.Clamp((double)sample.LatencyMs / maximum, 0, 1)));
            if (!SpikesOnly)
            {
                if (previous is { } p) dc.DrawLine(line, p, point);
                dc.DrawEllipse(LineBrush, null, point, 2, 2);
            }
            else if (sample.IsSpike) dc.DrawEllipse(LineBrush, null, point, 3, 3);
            previous = point;
        }
    }
}
