using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace OmniControl.App.Controls;

/// <summary>Recent temperatures. Compact in the list; with a scale and warm/hot zones in the editor.</summary>
public sealed class TrendChart : ThemedVisual
{
    private const int Capacity = 30;
    private const double WarmFrom = 75, HotFrom = 90, Low = 30, High = 100;

    public static readonly DependencyProperty SamplesProperty =
        Drawn<TrendChart, IReadOnlyList<double?>?>(nameof(Samples), null);
    public static readonly DependencyProperty IsCompactProperty = Drawn<TrendChart, bool>(nameof(IsCompact), false);

    public IReadOnlyList<double?>? Samples { get => (IReadOnlyList<double?>?)GetValue(SamplesProperty); set => SetValue(SamplesProperty, value); }
    public bool IsCompact { get => (bool)GetValue(IsCompactProperty); set => SetValue(IsCompactProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 16 || ActualHeight < 8) return;
        var plot = IsCompact
            ? new Rect(2, 3, ActualWidth - 6, ActualHeight - 6)
            : new Rect(36, 8, ActualWidth - 44, ActualHeight - 16);
        double low = Low, high = High;

        if (IsCompact)
        {
            double min = Samples?.Min() ?? 0, max = Samples?.Max() ?? 0;
            double center = (min + max) / 2, half = Math.Max(5, (max - min) / 2);
            (low, high) = (center - half, center + half);
        }
        double Y(double t) => plot.Bottom - (Math.Clamp(t, low, high) - low) / (high - low) * plot.Height;

        if (!IsCompact)
        {
            dc.DrawRectangle(Tint(Warm, 0.10), null, new Rect(new Point(plot.Left, Y(HotFrom)), new Point(plot.Right, Y(WarmFrom))));
            dc.DrawRectangle(Tint(Hot, 0.16), null, new Rect(new Point(plot.Left, Y(High)), new Point(plot.Right, Y(HotFrom))));
            var grid = new Pen(Track, 1);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            foreach (int t in new[] { 30, 50, 75, 90 })
            {
                double y = Math.Floor(Y(t)) + 0.5;
                dc.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
                var label = new FormattedText($"{t}°", CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight,
                    new Typeface("Bahnschrift"), 12, t >= 90 ? Hot : t >= 75 ? Warm : Soft, dpi);
                dc.DrawText(label, new Point(plot.Left - label.Width - 8, y - label.Height / 2));
            }
        }

        if (Samples is not { Count: > 0 } data) return;
        // New readings enter on the right; a missing reading leaves a gap.
        double X(int i) => plot.Right - (data.Count - 1 - i) * plot.Width / (Capacity - 1);
        var last = data[^1];
        var brush = last >= HotFrom ? Hot : last >= WarmFrom ? Warm : Fill;
        var line = new StreamGeometry();
        using (var path = line.Open())
        {
            bool open = false;
            for (int i = 0; i < data.Count; i++)
            {
                if (data[i] is not double t) { open = false; continue; }
                var p = new Point(X(i), Y(t));
                if (open) path.LineTo(p, true, true);
                else path.BeginFigure(p, false, false);
                open = true;
            }
        }
        dc.DrawGeometry(null, new Pen(brush, IsCompact ? 1.75 : 3) { LineJoin = PenLineJoin.Miter }, line);
        if (last is double now) Marker(dc, brush, null, new Point(X(data.Count - 1), Y(now)), IsCompact ? 3.5 : 7);
    }
}
