using System.Windows;
using System.Windows.Media;
using OmniControl.App.ViewModels;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace OmniControl.App.Controls;

/// <summary>Slanted blocks: every level in the app is built from them.</summary>
internal static class Slant
{
    private const double Lean = 0.45;

    public static void Block(DrawingContext dc, Brush? fill, Pen? pen, double x, double y, double width, double height)
    {
        double lean = height * Lean;
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Point(x + lean, y), true, true);
            path.PolyLineTo(new[] { new Point(x + width, y), new Point(x + width - lean, y + height), new Point(x, y + height) }, true, false);
        }
        dc.DrawGeometry(fill, pen, shape);
    }

    /// <summary>Fills an area with equal blocks. The brush for each one is chosen by its place, from 0 to 1.</summary>
    public static void Row(DrawingContext dc, Rect area, double pitch, Func<double, Brush> pick)
    {
        double lean = area.Height * Lean;
        int count = Math.Max(1, (int)Math.Round((area.Width - lean) / pitch));
        double step = (area.Width - lean) / count, gap = Math.Min(2.5, step * 0.35);
        for (int i = 0; i < count; i++)
            Block(dc, pick((i + 0.5) / count), null, area.Left + i * step, area.Top, step - gap + lean, area.Height);
    }
}

/// <summary>Open ring of ticks that lights up clockwise. Turns warm or hot past the given limits.</summary>
public sealed class Gauge : ThemedVisual
{
    public static readonly DependencyProperty ValueProperty = Drawn<Gauge, double?>(nameof(Value), null);
    public static readonly DependencyProperty MinimumProperty = Drawn<Gauge, double>(nameof(Minimum), 0);
    public static readonly DependencyProperty MaximumProperty = Drawn<Gauge, double>(nameof(Maximum), 100);
    public static readonly DependencyProperty WarmFromProperty = Drawn<Gauge, double>(nameof(WarmFrom), double.PositiveInfinity);
    public static readonly DependencyProperty HotFromProperty = Drawn<Gauge, double>(nameof(HotFrom), double.PositiveInfinity);
    public static readonly DependencyProperty ThicknessProperty = Drawn<Gauge, double>(nameof(Thickness), 10);
    public static readonly DependencyProperty SegmentsProperty = Drawn<Gauge, int>(nameof(Segments), 0);
    public static readonly DependencyProperty MarkProperty = Drawn<Gauge, double>(nameof(Mark), double.NaN);
    public static readonly DependencyProperty ToneProperty = Drawn<Gauge, Tone>(nameof(Tone), Tone.Calm);

    public double? Value { get => (double?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double WarmFrom { get => (double)GetValue(WarmFromProperty); set => SetValue(WarmFromProperty, value); }
    public double HotFrom { get => (double)GetValue(HotFromProperty); set => SetValue(HotFromProperty, value); }
    public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }

    /// <summary>A few long arcs instead of ticks, for a choice of steps.</summary>
    public int Segments { get => (int)GetValue(SegmentsProperty); set => SetValue(SegmentsProperty, value); }
    /// <summary>A limit shown as a line across the ring.</summary>
    public double Mark { get => (double)GetValue(MarkProperty); set => SetValue(MarkProperty, value); }
    /// <summary>For readings where low is the bad end, such as a battery.</summary>
    public Tone Tone { get => (Tone)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }

    private const double Start = 135, Sweep = 270;

    protected override void OnRender(DrawingContext dc)
    {
        double outer = Math.Min(ActualWidth, ActualHeight) / 2, inner = outer - Thickness;
        if (inner <= 0) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        Point At(double degrees, double r)
        {
            double a = degrees * Math.PI / 180;
            return new Point(center.X + r * Math.Cos(a), center.Y + r * Math.Sin(a));
        }

        int count = Segments > 0 ? Segments : Math.Clamp((int)(outer * Sweep / 180 * Math.PI / 9), 24, 96);
        double step = Sweep / count, lit = Value is double v && double.IsFinite(v) ? Part(v) : 0;
        var on = Value >= HotFrom || Tone == Tone.Hot ? Hot : Value >= WarmFrom || Tone == Tone.Warm ? Warm : Fill;
        Brush warmZone = Tint(Warm, 0.38), hotZone = Tint(Hot, 0.42);
        for (int i = 0; i < count; i++)
        {
            double place = (i + 0.5) / count, level = Minimum + place * (Maximum - Minimum);
            // The unlit part still shows where the colour is going to change.
            var brush = place <= lit ? on : level >= HotFrom ? hotZone : level >= WarmFrom ? warmZone : Track;
            double from = Start + i * step, to = from + (Segments > 0 ? step - 3 : step * 0.6), lean = Segments > 0 ? 1.5 : step * 0.6;
            var tick = new StreamGeometry();
            using (var path = tick.Open())
            {
                path.BeginFigure(At(from + lean, outer), true, true);
                path.ArcTo(At(to + lean, outer), new Size(outer, outer), 0, false, SweepDirection.Clockwise, true, false);
                path.LineTo(At(to, inner), true, false);
                path.ArcTo(At(from, inner), new Size(inner, inner), 0, false, SweepDirection.Counterclockwise, true, false);
            }
            dc.DrawGeometry(brush, null, tick);
        }
        if (Mark > Minimum && Mark < Maximum)
        {
            double at = Start + Part(Mark) * Sweep;
            // A dark gap keeps the line visible when the ring is lit on both sides.
            dc.DrawLine(new Pen(Surface, 16), At(at, inner - 1), At(at, outer + 1));
            dc.DrawLine(new Pen(Fill, 5), At(at, inner - 16), At(at, outer + 1));
        }
    }

    private double Part(double v) => Math.Clamp((v - Minimum) / (Maximum - Minimum), 0, 1);
}

/// <summary>Horizontal level.</summary>
public sealed class LevelBar : ThemedVisual
{
    public static readonly DependencyProperty PercentProperty = Drawn<LevelBar, double>(nameof(Percent), 0);
    public static readonly DependencyProperty ToneProperty = Drawn<LevelBar, Tone>(nameof(Tone), Tone.Calm);

    public double Percent { get => (double)GetValue(PercentProperty); set => SetValue(PercentProperty, value); }
    public Tone Tone { get => (Tone)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 8 || ActualHeight < 2) return;
        var on = Tone == Tone.Hot ? Hot : Tone == Tone.Warm ? Warm : Fill;
        Slant.Row(dc, new Rect(0, 0, ActualWidth, ActualHeight), 7, place => place * 100 <= Percent ? on : Track);
    }
}

/// <summary>Battery with its charge and the charge limit.</summary>
public sealed class BatteryBar : ThemedVisual
{
    public static readonly DependencyProperty PercentProperty = Drawn<BatteryBar, double>(nameof(Percent), 0);
    public static readonly DependencyProperty LimitProperty = Drawn<BatteryBar, double>(nameof(Limit), 100);

    public double Percent { get => (double)GetValue(PercentProperty); set => SetValue(PercentProperty, value); }
    public double Limit { get => (double)GetValue(LimitProperty); set => SetValue(LimitProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 16 || ActualHeight < 8) return;
        bool large = ActualHeight > 40;
        double line = large ? 2 : 1.5, gap = large ? 8 : 3.5, tip = large ? 10 : 4;
        var shell = new Rect(line / 2, line / 2, ActualWidth - tip - line, ActualHeight - line);
        dc.DrawGeometry(null, new Pen(Soft, line), CutBorder.Shape(shell, large ? 16 : 5));
        dc.DrawRectangle(Soft, null, new Rect(shell.Right + line / 2 + 1, ActualHeight * 0.3, tip - 2, ActualHeight * 0.4));

        var cells = Rect.Inflate(shell, -gap, -gap);
        var on = Percent <= 10 ? Hot : Percent <= 20 ? Warm : Fill;
        dc.PushClip(CutBorder.Shape(cells, large ? 12 : 3));
        double pitch = large ? cells.Width / 25 : 6;
        double lean = cells.Height * 0.45;
        // Start and end outside the shell so that the slanted cells fill it edge to edge.
        var wide = new Rect(cells.Left - lean, cells.Top, cells.Width + 2 * lean, cells.Height);
        Slant.Row(dc, wide, pitch, place =>
        {
            double x = wide.Left + place * (wide.Width - lean) + lean / 2;
            return (x - cells.Left) / cells.Width * 100 <= Percent ? on : Track;
        });
        dc.Pop();
        if (Limit is > 0 and < 100)
            dc.DrawRectangle(Ink, null, new Rect(cells.Left + cells.Width * Limit / 100 - line / 2, shell.Top - line / 2, large ? 3 : 2, shell.Height + line));
    }
}

/// <summary>Equalizer bands around a zero line, from -6 to +6 dB.</summary>
public sealed class EqBars : ThemedVisual
{
    public static readonly DependencyProperty GainsProperty = Drawn<EqBars, IReadOnlyList<double>?>(nameof(Gains), null);
    public IReadOnlyList<double>? Gains { get => (IReadOnlyList<double>?)GetValue(GainsProperty); set => SetValue(GainsProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        if (Gains is not { Count: > 0 } gains || ActualWidth < gains.Count * 2) return;
        double gap = Math.Max(1.5, ActualWidth / gains.Count * 0.3);
        double w = (ActualWidth - gap * (gains.Count - 1)) / gains.Count, mid = ActualHeight / 2;
        for (int i = 0; i < gains.Count; i++)
        {
            double h = Math.Clamp(gains[i] / 6, -1, 1) * (mid - 1);
            double top = Math.Min(mid - 1, mid - h), bottom = Math.Max(mid + 1, mid - h);
            dc.DrawRectangle(Fill, null, new Rect(i * (w + gap), top, w, bottom - top));
        }
    }
}

/// <summary>Shares of one whole: fine, needs attention, broken.</summary>
public sealed class ShareBar : ThemedVisual
{
    public static readonly DependencyProperty SharesProperty = Drawn<ShareBar, IReadOnlyList<double>?>(nameof(Shares), null);
    public IReadOnlyList<double>? Shares { get => (IReadOnlyList<double>?)GetValue(SharesProperty); set => SetValue(SharesProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 8) return;
        double fine = Shares?.ElementAtOrDefault(0) ?? 0, old = Shares?.ElementAtOrDefault(1) ?? 0, broken = Shares?.ElementAtOrDefault(2) ?? 0;
        double total = fine + old + broken;
        // Even one broken driver must stay visible, so it always gets a block at the end.
        double brokenFrom = broken > 0 ? 1 - Math.Max(broken / total, 9 / ActualWidth) : 1;
        double oldFrom = total > 0 ? Math.Min(fine / total, brokenFrom) : 0;
        Slant.Row(dc, new Rect(0, 0, ActualWidth, ActualHeight), 7,
            place => total <= 0 ? Track : place >= brokenFrom ? Hot : place >= oldFrom ? Warm : Fill);
    }
}
