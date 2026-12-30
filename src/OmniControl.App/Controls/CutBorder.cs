using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace OmniControl.App.Controls;

/// <summary>The surface shape of the app: corners cut off, or the whole box leaning when Lean is set.</summary>
public sealed class CutBorder : Decorator
{
    private static DependencyProperty Drawn<T>(string name, T initial, bool resizes = false) => DependencyProperty.Register(
        name, typeof(T), typeof(CutBorder), new FrameworkPropertyMetadata(initial,
            FrameworkPropertyMetadataOptions.AffectsRender | (resizes ? FrameworkPropertyMetadataOptions.AffectsMeasure : 0)));

    public static readonly DependencyProperty BackgroundProperty = Drawn<Brush?>(nameof(Background), null);
    public static readonly DependencyProperty BorderBrushProperty = Drawn<Brush?>(nameof(BorderBrush), null);
    public static readonly DependencyProperty BorderThicknessProperty = Drawn(nameof(BorderThickness), new Thickness(), true);
    public static readonly DependencyProperty PaddingProperty = Drawn(nameof(Padding), new Thickness(), true);
    public static readonly DependencyProperty CutProperty = Drawn(nameof(Cut), 10d);
    public static readonly DependencyProperty LeanProperty = Drawn(nameof(Lean), 0d);

    public Brush? Background { get => (Brush?)GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public Brush? BorderBrush { get => (Brush?)GetValue(BorderBrushProperty); set => SetValue(BorderBrushProperty, value); }
    public Thickness BorderThickness { get => (Thickness)GetValue(BorderThicknessProperty); set => SetValue(BorderThicknessProperty, value); }
    public Thickness Padding { get => (Thickness)GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }
    public double Cut { get => (double)GetValue(CutProperty); set => SetValue(CutProperty, value); }

    public double Lean { get => (double)GetValue(LeanProperty); set => SetValue(LeanProperty, value); }

    private double Stroke => BorderThickness.Left;

    public static Geometry Shape(Rect r, double cut)
    {
        cut = Math.Max(0, Math.Min(cut, Math.Min(r.Width, r.Height) / 2));
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Point(r.Left + cut, r.Top), true, true);
            path.PolyLineTo(new[]
            {
                new Point(r.Right, r.Top), new Point(r.Right, r.Bottom - cut), new Point(r.Right - cut, r.Bottom),
                new Point(r.Left, r.Bottom), new Point(r.Left, r.Top + cut)
            }, true, false);
        }
        shape.Freeze();
        return shape;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double s = Stroke;
        if (ActualWidth <= s || ActualHeight <= s) return;
        dc.DrawGeometry(Background, s > 0 && BorderBrush != null ? new Pen(BorderBrush, s) : null,
            Lean > 0 ? Leaning(new Rect(s / 2, s / 2, ActualWidth - s, ActualHeight - s), Lean)
                     : Shape(new Rect(s / 2, s / 2, ActualWidth - s, ActualHeight - s), Cut));
    }

    private static Geometry Leaning(Rect r, double lean)
    {
        lean = Math.Min(lean, r.Width / 2);
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Point(r.Left + lean, r.Top), true, true);
            path.PolyLineTo(new[] { new Point(r.Right, r.Top), new Point(r.Right - lean, r.Bottom), new Point(r.Left, r.Bottom) }, true, false);
        }
        shape.Freeze();
        return shape;
    }

    protected override Size MeasureOverride(Size available)
    {
        double w = Padding.Left + Padding.Right + 2 * Stroke, h = Padding.Top + Padding.Bottom + 2 * Stroke;
        if (Child == null) return new Size(w, h);
        Child.Measure(new Size(Math.Max(0, available.Width - w), Math.Max(0, available.Height - h)));
        return new Size(Child.DesiredSize.Width + w, Child.DesiredSize.Height + h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double s = Stroke;
        Child?.Arrange(new Rect(Padding.Left + s, Padding.Top + s,
            Math.Max(0, final.Width - Padding.Left - Padding.Right - 2 * s), Math.Max(0, final.Height - Padding.Top - Padding.Bottom - 2 * s)));
        return final;
    }
}
