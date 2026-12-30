using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OmniControl.App.ViewModels;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Color = System.Windows.Media.Color;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace OmniControl.App.Controls;

public sealed class FanCurveChart : ThemedVisual
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(IReadOnlyList<FanPoint>), typeof(FanCurveChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnPointsChanged));
    public static readonly DependencyProperty TemperatureProperty = DependencyProperty.Register(
        nameof(Temperature), typeof(double?), typeof(FanCurveChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<FanPoint>? Points
    {
        get => (IReadOnlyList<FanPoint>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public double? Temperature
    {
        get => (double?)GetValue(TemperatureProperty);
        set => SetValue(TemperatureProperty, value);
    }

    private static void OnPointsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chart = (FanCurveChart)d;
        if (e.OldValue is IReadOnlyList<FanPoint> oldPoints)
            foreach (var p in oldPoints) PropertyChangedEventManager.RemoveHandler(p, chart.OnDutyChanged, string.Empty);
        // The points outlive the page, so they must not hold on to its chart.
        if (e.NewValue is IReadOnlyList<FanPoint> points)
            foreach (var p in points) PropertyChangedEventManager.AddHandler(p, chart.OnDutyChanged, string.Empty);
    }

    private void OnDutyChanged(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();

    private int _drag = -1;
    private int _hover = -1;
    private int _key;

    public FanCurveChart()
    {
        Focusable = true;
        IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
    }

    // Left and right choose a point, up and down move it.
    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Points is not { Count: > 0 } points) return;
        switch (e.Key)
        {
            case Key.Left: _key = Math.Max(0, _key - 1); break;
            case Key.Right: _key = Math.Min(points.Count - 1, _key + 1); break;
            case Key.Up: points[_key].Duty += 5; break;
            case Key.Down: points[_key].Duty -= 5; break;
            default: return;
        }
        e.Handled = true;
        InvalidateVisual();
    }

    private Rect Plot => new(44, 16, Math.Max(1, ActualWidth - 68), Math.Max(1, ActualHeight - 48));
    private double X(double t) => Plot.Left + (Math.Clamp(t, 30, 100) - 30) / 70 * Plot.Width;
    private double Y(double duty) => Plot.Bottom - duty / 100 * Plot.Height;
    private Point Position(FanPoint p) => new(X(p.Temperature), Y(p.Duty));

    private int Hit(Point mouse)
    {
        if (Points != null)
            for (int i = 0; i < Points.Count; i++)
                if ((mouse - Position(Points[i])).LengthSquared <= 14 * 14) return i;
        return -1;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        int index = Hit(e.GetPosition(this));
        if (index < 0 || !CaptureMouse()) return;
        _drag = _key = index;
        Focus();
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var mouse = e.GetPosition(this);
        if (_drag >= 0 && Points != null)
        {
            Points[_drag].Duty = (int)Math.Round((Plot.Bottom - mouse.Y) * 20 / Plot.Height) * 5;
            return;
        }
        SetHover(Hit(mouse));
    }

    private void SetHover(int index)
    {
        if (index == _hover) return;
        _hover = index;
        Cursor = index >= 0 ? System.Windows.Input.Cursors.SizeNS : null;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (!IsMouseCaptured) SetHover(-1);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _drag = -1;
        SetHover(-1);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Points is not { Count: > 0 } points || ActualWidth < 90 || ActualHeight < 60) return;
        var grid = new Pen(Track, 1);
        var now = Temperature >= 90 ? Hot : Temperature >= 75 ? Warm : Ink;
        var dpi = VisualTreeHelper.GetDpi(this);
        var font = new Typeface("Bahnschrift");
        FormattedText Label(string text, Brush color) => new(text, CultureInfo.CurrentCulture,
            System.Windows.FlowDirection.LeftToRight, font, 12, color, dpi.PixelsPerDip);
        dc.DrawRectangle(System.Windows.Media.Brushes.Transparent, null, new Rect(RenderSize));
        dc.DrawRectangle(Tint(Warm, 0.10), null, new Rect(new Point(X(75), Plot.Top), new Point(X(90), Plot.Bottom)));
        dc.DrawRectangle(Tint(Hot, 0.16), null, new Rect(new Point(X(90), Plot.Top), new Point(X(100), Plot.Bottom)));

        for (int d = 0; d <= 100; d += 25)
        {
            double y = Math.Floor(Y(d)) + 0.5;
            dc.DrawLine(grid, new Point(Plot.Left, y), new Point(Plot.Right, y));
            var text = Label($"{d}%", Soft);
            dc.DrawText(text, new Point(Plot.Left - text.Width - 8, y - text.Height / 2));
        }
        for (int t = 30; t <= 100; t += 10)
        {
            double x = Math.Floor(X(t)) + 0.5;
            dc.DrawLine(grid, new Point(x, Plot.Top), new Point(x, Plot.Bottom));
            var text = Label($"{t}°", Soft);
            dc.DrawText(text, new Point(x - text.Width / 2, Plot.Bottom + 8));
        }

        var area = new StreamGeometry();
        using (var path = area.Open())
        {
            path.BeginFigure(new Point(X(points[0].Temperature), Plot.Bottom), true, false);
            for (int i = 0; i < points.Count; i++) path.LineTo(Position(points[i]), i > 0, false);
            path.LineTo(new Point(X(points[^1].Temperature), Plot.Bottom), false, false);
        }
        dc.DrawGeometry(Tint(Fill, 0.14), new Pen(Fill, 3) { LineJoin = PenLineJoin.Miter }, area);

        if (Temperature is double current && double.IsFinite(current))
        {
            var marker = new Pen(now, 2);
            dc.DrawLine(marker, new Point(X(current), Plot.Top), new Point(X(current), Plot.Bottom));
            dc.DrawEllipse(now, null, new Point(X(current), Plot.Bottom), 3, 3);
        }

        var ring = new Pen(Fill, 3);
        for (int i = 0; i < points.Count; i++)
        {
            var pt = Position(points[i]);
            bool active = i == (_drag >= 0 ? _drag : _hover >= 0 ? _hover : IsKeyboardFocused ? _key : -1);
            if (active) Marker(dc, Tint(Fill, 0.18), null, pt, 18);
            Marker(dc, Surface, ring, pt, active ? 11 : 8);
            if (!active) continue;
            var label = Label($"{points[i].Temperature}°  {points[i].Duty}%", Surface);
            var rect = new Rect(Math.Clamp(pt.X - label.Width / 2 - 8, 0, Math.Max(0, ActualWidth - label.Width - 16)),
                pt.Y < 44 ? pt.Y + 14 : pt.Y - 42, label.Width + 16, 28);
            dc.DrawGeometry(Ink, null, CutBorder.Shape(rect, 6));
            dc.DrawText(label, new Point(rect.Left + 8, rect.Top + 5));
        }
    }
}
