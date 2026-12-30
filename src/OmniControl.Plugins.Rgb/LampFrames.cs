using OmniControl.Core.Models;

namespace OmniControl.Plugins.Rgb;

/// <summary>Reusable buffers for a whole-device colour or the individual keys of a keyboard.</summary>
internal sealed class LampFrames
{
    private readonly LightBrush _brush;
    private readonly KeyboardLamps? _keys;
    private readonly KeyPlace _center;
    private readonly byte[][] _range;
    private readonly RogFeedback? _feedback;
    private readonly bool _mouse, _animated;
    private readonly double _level;
    private FeedbackKind? _last;
    internal bool NeedsRestore => _last is FeedbackKind.Idle or FeedbackKind.Key or FeedbackKind.Warning;

    public LampFrames(LightState state, KeyboardLamps? keyboard, KeyPlace center, byte reportId, int length, int lampCount,
        RogFeedback? feedback = null, bool mouse = false)
    {
        (_brush, _center) = (new LightBrush(state), center);
        bool dark = state.Effect == RgbEffectMode.Off || state.Brightness == 0;
        // One colour for all lamps is one report instead of eleven.
        _keys = keyboard;
        _feedback = dark ? null : feedback;
        _level = Math.Clamp(state.Brightness, 0, 100) / 100d;
        _animated = LightingPattern.IsAnimated(state.Effect);
        _mouse = mouse;
        _range = [HidPeripheralRgbPlugin.BuildLampRangeUpdateReport(reportId, length, 0, (ushort)(lampCount - 1), 0, 0, 0, dark ? (byte)0 : (byte)255)];
    }

    public byte[][] Render(double now, bool restore = false)
    {
        var frame = restore ? default : _feedback?.Sample(now, _mouse, _level) ?? default;
        if (_feedback != null && _last == frame.Kind && (frame.Kind == FeedbackKind.Idle ||
            frame.Kind == FeedbackKind.Base && !_animated)) return [];
        _last = frame.Kind;
        if (_keys != null && (frame.Kind == FeedbackKind.Key || frame.Kind == FeedbackKind.Base && !_brush.IsUniform))
            return _keys.Render(_brush, now, frame);
        // A single-key afterglow never travels through the middle. Mirror the hit itself.
        var c = frame.Paint(_brush.At(now, _center.X, _center.Y), _mouse && frame.Response == KeyResponse.Glow ? frame.Origin : _center).ForLamps();
        var data = _range[0];
        (data[6], data[7], data[8]) = (c.R, c.G, c.B);
        return _range;
    }
}
