using OmniControl.Core.Models;

namespace OmniControl.Plugins.Rgb;

/// <summary>Transient lighting only. Keep a position until the flash fades, never a key history.</summary>
public sealed class RogFeedback
{
    private readonly object _gate = new();
    private KeyPlace _origin;
    private KeyResponse _response;
    private double _hit = double.NegativeInfinity, _flash = double.NegativeInfinity, _duration;
    private bool _follow, _idle;
    private double _timestamp = double.NaN;
    private KeyFrame _frame;

    internal void Configure(DevicePreferences settings)
    {
        lock (_gate)
        {
            _response = settings.Response;
            _duration = Math.Clamp(settings.FadeMs, 400, 2000) / 1000d;
            _follow = settings.FollowMouse;
            if (!settings.IdleLights) _idle = false;
            if (!settings.FlashCharge) _flash = double.NegativeInfinity;
            if (_response == KeyResponse.None) Forget();
        }
    }

    public void SetIdle(bool idle)
    {
        lock (_gate)
        {
            _idle = idle;
            if (idle) Forget();
        }
    }

    internal void Hit(KeyPlace place, double now)
    {
        lock (_gate)
        {
            if (_response == KeyResponse.None) return;
            (_origin, _hit, _idle) = (place, now, false);
        }
    }

    internal void Flash(double now) { lock (_gate) _flash = now; }

    private void Forget() => (_origin, _hit) = (default, double.NegativeInfinity);

    internal void ClearHit()
    {
        lock (_gate)
        {
            Forget();
            _frame = default;
            _timestamp = double.NaN;
        }
    }

    internal KeyFrame Sample(double now, bool mouse, double brightness)
    {
        lock (_gate)
        {
            // The key can arrive between the keyboard and mouse reports of one tick.
            if (_timestamp != now)
            {
                _timestamp = now;
                double age = now - _hit;
                if (age >= _duration) Forget();
                double flash = now - _flash;
                _frame = _idle ? new(FeedbackKind.Idle) :
                    flash is >= 0 and < 1.8 ? new(FeedbackKind.Warning, Progress: flash % 0.6) :
                    age >= 0 && age < _duration ? new(FeedbackKind.Key, _origin, age / _duration, _response) : default;
            }
            if (mouse && (!_follow || _frame.Kind != FeedbackKind.Key)) return default;
            return _frame with { Level = brightness };
        }
    }
}

internal enum FeedbackKind { Base, Idle, Warning, Key }

internal readonly record struct KeyFrame(FeedbackKind Kind, KeyPlace Origin = default,
    double Progress = 0, KeyResponse Response = KeyResponse.None, double Level = 1)
{
    public RgbColor Paint(RgbColor original, KeyPlace at)
    {
        if (Kind == FeedbackKind.Base) return original;
        if (Kind == FeedbackKind.Idle) return default;
        if (Kind == FeedbackKind.Warning)
            return Progress < 0.3 ? new((byte)(255 * Level), (byte)(95 * Level), 0) : default;

        double dx = at.X - Origin.X, dy = at.Y - Origin.Y;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        double mix = Response == KeyResponse.Glow ? (distance < 5 ? 1 - Progress : 0)
            : Math.Max(0, 1 - Math.Abs(distance - Math.Max(0, Progress - 0.12) * 380) / 37) * (1 - Progress * 0.7);
        if (mix <= 0) return original;
        // A cool or warm accent, so the hit remains visible on white as well as on blue.
        var accent = original.B > 120 * Level ? new RgbColor(255, 78, 34) : new RgbColor(70, 218, 255);
        double level = Level;
        byte Blend(byte a, byte b) => (byte)Math.Clamp(Math.Round(a * (1 - mix) + b * level * mix), 0, 255);
        return new(Blend(original.R, accent.R), Blend(original.G, accent.G), Blend(original.B, accent.B));
    }
}
