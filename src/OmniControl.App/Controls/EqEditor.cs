using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using OmniControl.App.ViewModels;
using OmniControl.Plugins.Peripherals.Audio;
using Brush = System.Windows.Media.Brush;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace OmniControl.App.Controls;

/// <summary>Ten equalizer bands. Drag a band or use the arrow keys; a double click returns it to zero.</summary>
public sealed class EqEditor : ThemedVisual
{
    public static readonly DependencyProperty BandsProperty = DependencyProperty.Register(
        nameof(Bands), typeof(IReadOnlyList<EqBand>), typeof(EqEditor),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) =>
        {
            var editor = (EqEditor)d;
            foreach (var band in e.OldValue as IReadOnlyList<EqBand> ?? Array.Empty<EqBand>()) PropertyChangedEventManager.RemoveHandler(band, editor.OnGain, nameof(EqBand.Gain));
            foreach (var band in e.NewValue as IReadOnlyList<EqBand> ?? Array.Empty<EqBand>()) PropertyChangedEventManager.AddHandler(band, editor.OnGain, nameof(EqBand.Gain));
        }));
    public static readonly DependencyProperty IsLitProperty = Drawn<EqEditor, bool>(nameof(IsLit), true);

    public IReadOnlyList<EqBand>? Bands { get => (IReadOnlyList<EqBand>?)GetValue(BandsProperty); set => SetValue(BandsProperty, value); }
    /// <summary>Off while the sound goes out unchanged.</summary>
    public bool IsLit { get => (bool)GetValue(IsLitProperty); set => SetValue(IsLitProperty, value); }

    private int _drag = -1, _hover = -1, _key;

    public EqEditor()
    {
        Focusable = true;
        IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
    }

    private void OnGain(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();

    private const double Top = 30, Bottom = 26;
    private double Column => ActualWidth / Math.Max(1, Bands?.Count ?? 1);
    private double X(int band) => (band + 0.5) * Column;
    private double Y(double gain) => Top + (1 - (gain / EqFilter.MaxGainDb + 1) / 2) * (ActualHeight - Top - Bottom);
    private int Hit(Point mouse) => Bands == null ? -1 : Math.Clamp((int)(mouse.X / Column), 0, Bands.Count - 1);
    private double GainAt(Point mouse) => (1 - (mouse.Y - Top) / (ActualHeight - Top - Bottom)) * 2 * EqFilter.MaxGainDb - EqFilter.MaxGainDb;

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Bands is not { Count: > 0 } bands) return;
        switch (e.Key)
        {
            case Key.Left: _key = Math.Max(0, _key - 1); break;
            case Key.Right: _key = Math.Min(bands.Count - 1, _key + 1); break;
            case Key.Up: bands[_key].Gain += 1; break;
            case Key.Down: bands[_key].Gain -= 1; break;
            case Key.D0 or Key.NumPad0: bands[_key].Gain = 0; break;
            default: return;
        }
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        int band = Hit(e.GetPosition(this));
        if (band < 0) return;
        Focus();
        _key = band;
        e.Handled = true;
        if (e.ClickCount == 2) { Bands![band].Gain = 0; return; }
        if (CaptureMouse()) _drag = band;
        Bands![band].Gain = GainAt(e.GetPosition(this));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag >= 0) Bands![_drag].Gain = GainAt(e.GetPosition(this));
        else SetHover(Hit(e.GetPosition(this)));
    }

    private void SetHover(int band)
    {
        if (band == _hover) return;
        _hover = band;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e) { if (!IsMouseCaptured) SetHover(-1); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (IsMouseCaptured) ReleaseMouseCapture(); }
    protected override void OnLostMouseCapture(MouseEventArgs e) { _drag = -1; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        if (Bands is not { Count: > 0 } bands || ActualHeight < Top + Bottom + 20) return;
        dc.DrawRectangle(System.Windows.Media.Brushes.Transparent, null, new Rect(RenderSize));
        double pixels = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Label(string text, Brush color, double size) => new(text, CultureInfo.CurrentCulture,
            System.Windows.FlowDirection.LeftToRight, new Typeface("Bahnschrift"), size, color, pixels);

        double zero = Math.Floor(Y(0)) + 0.5, width = Math.Min(20, Column * 0.5);
        dc.DrawLine(new Pen(Track, 1), new Point(0, zero), new Point(ActualWidth, zero));
        int active = _drag >= 0 ? _drag : _hover >= 0 ? _hover : IsKeyboardFocused ? _key : -1;
        for (int i = 0; i < bands.Count; i++)
        {
            double x = X(i), y = Y(bands[i].Gain);
            dc.DrawLine(new Pen(Track, 2), new Point(x, Y(EqFilter.MaxGainDb)), new Point(x, Y(-EqFilter.MaxGainDb)));
            var fill = IsLit ? Fill : Soft;
            if (Math.Abs(y - zero) > 1) dc.DrawRectangle(Tint(fill, 0.35), null, new Rect(new Point(x - width / 2, zero), new Point(x + width / 2, y)));
            Slant.Block(dc, i == active ? Ink : fill, null, x - width / 2 - 3, y - 4, width + 6, 8);

            var hz = Label(bands[i].Label, i == active ? Ink : Soft, 13);
            dc.DrawText(hz, new Point(x - hz.Width / 2, ActualHeight - hz.Height));
            if (i != active && bands[i].Gain == 0) continue;
            var db = Label(bands[i].Gain.ToString("+0.#;−0.#;0", CultureInfo.CurrentCulture), i == active ? Ink : Soft, 13);
            dc.DrawText(db, new Point(x - db.Width / 2, 4));
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}
