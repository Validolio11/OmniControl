using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using Color = System.Windows.Media.Color;

namespace OmniControl.App.Controls;

/// <summary>A keyboard in its true size, one unit for one millimetre, painted by the same brush as the real one.</summary>
public sealed class KeyboardPreview : FrameworkElement
{
    public static readonly DependencyProperty KeyboardProperty = DependencyProperty.Register(nameof(Keyboard), typeof(LightKeyboard),
        typeof(KeyboardPreview), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure, ChangeLayout));
    public static readonly DependencyProperty LightProperty = DependencyProperty.Register(nameof(Light), typeof(LightState),
        typeof(KeyboardPreview), new PropertyMetadata(null, Update));

    public LightKeyboard? Keyboard { get => (LightKeyboard?)GetValue(KeyboardProperty); set => SetValue(KeyboardProperty, value); }
    public LightState? Light { get => (LightState?)GetValue(LightProperty); set => SetValue(LightProperty, value); }

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(66) };
    private readonly List<(Rect Bounds, SolidColorBrush Fill)> _keys = new();
    private LightBrush? _brush;

    public KeyboardPreview()
    {
        _timer.Tick += (_, _) => Paint(LightingPattern.Now);
        Loaded += (_, _) =>
        {
            // A minimized window still counts as visible.
            if (_window != null) _window.StateChanged -= OnWindowChanged;
            _window = Window.GetWindow(this);
            if (_window != null) _window.StateChanged += OnWindowChanged;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            if (_window != null) _window.StateChanged -= OnWindowChanged;
            _window = null;
        };
        IsVisibleChanged += (_, _) => Refresh();
    }

    private Window? _window;
    private void OnWindowChanged(object? sender, EventArgs e) => Refresh();

    private static void Update(DependencyObject sender, DependencyPropertyChangedEventArgs e) => ((KeyboardPreview)sender).Refresh();

    private static void ChangeLayout(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var preview = (KeyboardPreview)sender;
        preview._keys.Clear();
        if (e.NewValue is LightKeyboard { Lamps: { } lamps } keyboard) preview.PlaceLamps(lamps, keyboard.Size);
        else if (e.NewValue is LightKeyboard plain)
            foreach (var key in LaptopPicture.Keys(plain.Size.Width, plain.Size.Height))
                preview._keys.Add((new Rect(key.X, key.Y, key.Width, key.Height), new SolidColorBrush()));
        preview.Refresh();
    }

    private void PlaceLamps(IReadOnlyList<KeyLight> lamps, KeyboardSize size)
    {
        // A keyboard reports the centres of its lamps, those of the narrow strip above the keys as well.
        // Each wide key extends the same distance on both sides of its centre.
        double across = size.Width / 224, down = size.Height / 80;
        var keys = new (Rect, SolidColorBrush)[lamps.Count];
        foreach (var row in Enumerable.Range(0, lamps.Count).GroupBy(i => lamps[i].Y))
        {
            bool strip = row.Key < 0.1;
            double left = 2 * across;
            foreach (var i in row.OrderBy(i => lamps[i].X))
            {
                double x = size.Width * lamps[i].X, y = size.Height * lamps[i].Y, height = (strip ? 2.5 : 11.5) * down;
                double width = strip ? 12 * across : Math.Max(5 * across, 2 * (x - left) - 2 * across);
                if (!strip) left = 2 * x - left;
                keys[i] = (new Rect(x - width / 2, y - height / 2, width, height), new SolidColorBrush());
            }
        }
        _keys.AddRange(keys);
    }

    private void Refresh()
    {
        _brush = Light is { } light && Keyboard is { } keyboard ? new LightBrush(light, keyboard.Size.Area) : null;
        _timer.IsEnabled = IsLoaded && IsVisible && _window?.WindowState != WindowState.Minimized && Light is { Brightness: > 0 } shown && LightingPattern.IsAnimated(shown.Effect);
        Paint(LightingPattern.Now);
    }

    private void Paint(double now)
    {
        if (_brush == null || Keyboard is not { } keyboard) return;
        var (width, height, area) = (keyboard.Size.Width, keyboard.Size.Height, keyboard.Size.Area);
        if (area > 0)
        {
            var lights = Enumerable.Range(0, (int)Math.Round(width / area)).Select(i => _brush.At(now, (i + 0.5) * area - width / 2, 0)).ToArray();
            foreach (var (bounds, fill) in _keys) fill.Color = Display(LaptopPicture.Between(lights, bounds.X + bounds.Width / 2, width));
        }
        else
            for (int i = 0; i < _keys.Count; i++)
                _keys[i].Fill.Color = Display(_brush.At(now, (keyboard.Lamps![i].X - 0.5) * width, (keyboard.Lamps[i].Y - 0.5) * height));
    }

    // A faint key silhouette stays visible with the light off.
    private static Color Display(RgbColor c) => Color.FromRgb((byte)(30 + c.R * 0.88), (byte)(30 + c.G * 0.88), (byte)(30 + c.B * 0.88));

    protected override System.Windows.Size MeasureOverride(System.Windows.Size available) => Keyboard is { } keyboard ? new(keyboard.Size.Width, keyboard.Size.Height) : default;

    protected override void OnRender(DrawingContext dc)
    {
        foreach (var (bounds, brush) in _keys) dc.DrawRectangle(brush, null, bounds);
    }
}
