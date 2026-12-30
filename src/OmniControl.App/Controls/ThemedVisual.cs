using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace OmniControl.App.Controls;

/// <summary>Base for drawn indicators. Brushes come from the shared style in Controls.xaml.</summary>
public abstract class ThemedVisual : FrameworkElement
{
    private static DependencyProperty Paint(string name) => DependencyProperty.Register(
        name, typeof(Brush), typeof(ThemedVisual),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = Paint(nameof(Fill));
    public static readonly DependencyProperty TrackProperty = Paint(nameof(Track));
    public static readonly DependencyProperty InkProperty = Paint(nameof(Ink));
    public static readonly DependencyProperty SoftProperty = Paint(nameof(Soft));
    public static readonly DependencyProperty WarmProperty = Paint(nameof(Warm));
    public static readonly DependencyProperty HotProperty = Paint(nameof(Hot));
    public static readonly DependencyProperty SurfaceProperty = Paint(nameof(Surface));

    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush Ink { get => (Brush)GetValue(InkProperty); set => SetValue(InkProperty, value); }
    public Brush Soft { get => (Brush)GetValue(SoftProperty); set => SetValue(SoftProperty, value); }
    public Brush Warm { get => (Brush)GetValue(WarmProperty); set => SetValue(WarmProperty, value); }
    public Brush Hot { get => (Brush)GetValue(HotProperty); set => SetValue(HotProperty, value); }
    public Brush Surface { get => (Brush)GetValue(SurfaceProperty); set => SetValue(SurfaceProperty, value); }

    protected static DependencyProperty Drawn<TOwner, T>(string name, T initial) => DependencyProperty.Register(
        name, typeof(T), typeof(TOwner),
        new FrameworkPropertyMetadata(initial, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Diamond marker for points on a chart.</summary>
    protected static void Marker(DrawingContext dc, Brush fill, System.Windows.Media.Pen? pen, System.Windows.Point at, double size)
    {
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new System.Windows.Point(at.X, at.Y - size), true, true);
            path.PolyLineTo(new[] { new System.Windows.Point(at.X + size, at.Y), new System.Windows.Point(at.X, at.Y + size), new System.Windows.Point(at.X - size, at.Y) }, true, false);
        }
        dc.DrawGeometry(fill, pen, shape);
    }

    protected static Brush Tint(Brush brush, double opacity)
    {
        var tinted = brush.Clone();
        tinted.Opacity = opacity;
        tinted.Freeze();
        return tinted;
    }
}
