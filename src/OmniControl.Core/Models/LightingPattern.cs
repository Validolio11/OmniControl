namespace OmniControl.Core.Models;

/// <summary>What is common to all effects: one clock for the preview and every device. No device I/O.</summary>
public static class LightingPattern
{
    public static double Now => Environment.TickCount64 / 1000.0;

    public static bool IsSoftware(RgbEffectMode mode) => mode is >= RgbEffectMode.Sweep and <= RgbEffectMode.Sunset;
    public static bool IsAnimated(RgbEffectMode mode) =>
        mode is RgbEffectMode.Breathing or RgbEffectMode.ColorCycle or RgbEffectMode.Wave || IsSoftware(mode);
    /// <summary>Begins with the one colour chosen for all effects; the others bring colours of their own.</summary>
    public static bool UsesColor(RgbEffectMode mode) => LightLook.For(mode).Palette == null && mode != RgbEffectMode.Off;
    /// <summary>Light comes and goes here, so there is a background between the bands.</summary>
    public static bool HasBackground(RgbEffectMode mode) => mode is RgbEffectMode.Breathing or RgbEffectMode.Heartbeat or RgbEffectMode.Sweep
        or RgbEffectMode.Pendulum or RgbEffectMode.Ripple or RgbEffectMode.Sparkles or RgbEffectMode.Ocean;
    /// <summary>The whole device breathes at once.</summary>
    public static bool HasPlaces(RgbEffectMode mode) => mode is not (RgbEffectMode.Breathing or RgbEffectMode.Heartbeat or RgbEffectMode.Off);

    public static RgbColor At(LightState state, double now, double x = 0, double y = 0) => new LightBrush(state).At(now, x, y);
}

/// <summary>
/// Paints one light: gives the colour of any place at any moment. Places are millimetres from the middle of the keyboard, so
/// a band of five centimetres is five centimetres on each of them, and two keyboards show the same colours at the same moment.
/// </summary>
public sealed class LightBrush
{
    /// <summary>Half of the way a pendulum swings, a little less than half of an ordinary keyboard.</summary>
    private const double Swing = 150;
    private readonly LightState _state;
    private readonly LightLook _look;
    private readonly RgbColor[] _palette;
    private readonly double _level, _size, _steep, _background;

    /// <param name="area">Width of one light in millimetres. Where it is as wide as a third of the keyboard, narrow bands would jump
    /// over whole lights and seem to run backwards, so there they are made wide enough to be followed.</param>
    public LightBrush(LightState state, double area = 0)
    {
        _state = state;
        _look = state.Look ?? LightLook.For(state.Effect);
        _palette = LightLook.Split(_look.Palette, state.Hex);
        _level = state.Effect == RgbEffectMode.Off ? 0 : Math.Clamp(state.Brightness, 0, 100) / 100.0;
        _size = Math.Clamp(_look.Size, 0, LightLook.WidestSize) * 10;
        if (area > 0 && _size > 0)
            _size = Math.Max(_size, state.Effect switch
            {
                RgbEffectMode.Sweep or RgbEffectMode.Ripple or RgbEffectMode.Ocean => area * 1.5,
                RgbEffectMode.Static or RgbEffectMode.Pendulum => area,
                _ => area * 3 / _palette.Length
            });
        // Such a light also takes a few steps a second, and a hard edge would be seen as a blink.
        double sharpness = Math.Clamp(_look.Sharpness, 0, 100) * (area > 0 && state.Effect != RgbEffectMode.Static ? 0.5 : 1);
        _steep = 1 / (1 - 0.96 * sharpness / 100);
        _background = Math.Clamp(_look.Background, 0, 100) / 100.0;
    }

    /// <summary>All places have one colour, so a device needs only one.</summary>
    public bool IsUniform => _level == 0 || !LightingPattern.HasPlaces(_state.Effect) || _size == 0 && _state.Effect is not (RgbEffectMode.Sparkles or RgbEffectMode.Pendulum)
        || _state.Effect == RgbEffectMode.Static && _palette.Length == 1;

    public RgbColor At(double now, double x, double y)
    {
        if (_level == 0) return default;
        // One width for everything means one colour everywhere, also for the effects that waver from key to key.
        if (IsUniform) (x, y) = (0, 0);
        double t = _state.Speed.At(now), way = _look.Direction switch
        {
            LightDirection.Left => -x,
            LightDirection.Down => y,
            LightDirection.Up => -y,
            LightDirection.Out => Math.Sqrt(x * x + y * y),
            LightDirection.In => -Math.Sqrt(x * x + y * y),
            _ => x
        };
        double u = _size == 0 ? 0 : way / _size;
        switch (_state.Effect)
        {
            case RgbEffectMode.Static: return Lit(Colour(_size == 0 ? 0 : u + (_palette.Length - 1) / 2.0), 1);
            case RgbEffectMode.Breathing: return Beat(t / 3.2, 0.5 - 0.5 * Math.Cos(Math.Tau * t / 3.2));
            case RgbEffectMode.Heartbeat:
                double beat = t / 1.6, part = beat - Math.Floor(beat);
                return Beat(beat, Math.Max(Bump(part, 0.12, 0.10), 0.75 * Bump(part, 0.36, 0.12)));
            case RgbEffectMode.Sweep:
            case RgbEffectMode.Ripple:
                double p = t / 1.4 - u / 2;
                return Beat(p, 1 - Math.Abs(2 * (p - Math.Floor(p)) - 1));
            case RgbEffectMode.Pendulum:
                double half = Math.Max(_size, 20) / 2, swing = Math.Max(0, Swing - half);
                bool isRing = _look.Direction is LightDirection.Out or LightDirection.In;
                double at = isRing ? swing * (0.5 - 0.5 * Math.Cos(Math.Tau * t / 4)) : swing * Math.Sin(Math.Tau * t / 4);
                return Beat(t / 2 + (isRing ? 0 : 0.5), 1 - Math.Abs((isRing ? Math.Abs(way) : way) - at) / (2 * half));
            case RgbEffectMode.Sparkles: return Spark(t, x, y);
            case RgbEffectMode.Fire:
                double h = u * 0.9, flame = 0.5 + 0.27 * Math.Sin(Math.Tau * (t / 1.3 - h) + x * 0.055) + 0.18 * Math.Sin(Math.Tau * (t / 0.83 - h * 1.7) - x * 0.031)
                    + 0.15 * Math.Sin(Math.Tau * t / 0.47 + x * 0.12 + y * 0.09);
                return Lit(Blend(Math.Clamp(flame, 0, 1) * (_palette.Length - 1), isRound: false), 1);
            case RgbEffectMode.Ocean:
                double swell = 0.5 + 0.5 * Math.Sin(Math.Tau * (t / 2.6 - u * 0.5) + y * 0.04);
                return Lit(Colour(t / 2.2 - u + 0.2 * Math.Sin(t + y * 0.05)), _background + (1 - _background) * swell);
            case RgbEffectMode.Aurora:
                return Lit(Colour(t / 2.6 - u + 0.45 * Math.Sin(Math.Tau * t / 7 + x * 0.02) + 0.25 * Math.Sin(Math.Tau * t / 4.3 + y * 0.06)), 1);
            case RgbEffectMode.Duet: return Lit(Colour(t / 2 - u), 1);
            case RgbEffectMode.Sunset: return Lit(Colour(t / 4 - u), 1);
            default: return Lit(Colour(t / 1.5 - u), 1);
        }
    }

    /// <summary>A light that comes and goes. Every time it takes the next colour, which changes while it is dark.</summary>
    private RgbColor Beat(double count, double strength)
        => Lit(_palette[Turn((long)Math.Floor(count))], _background + (1 - _background) * Edge(strength));

    /// <summary>Every key by itself: a short flash, then a pause of its own length.</summary>
    private RgbColor Spark(double t, double x, double y)
    {
        uint place = Mix((uint)(int)Math.Round(x / 5), (uint)(int)Math.Round(y / 5));
        double turn = t / (1.1 + place % 97 / 97.0) + place % 1009 / 1009.0;
        long count = (long)Math.Floor(turn);
        uint chance = Mix(place, (uint)count);
        double part = turn - count, share = 0.1 + 0.035 * Math.Clamp(_look.Size, 0, LightLook.WidestSize);
        double flash = chance % 1000 / 1000.0 < share ? part < 0.12 ? part / 0.12 : Math.Pow(1 - (part - 0.12) / 0.88, 2.5) : 0;
        return Lit(_palette[chance / 1000 % (uint)_palette.Length], _background + (1 - _background) * flash);
    }

    private RgbColor Colour(double place) => Blend(place, isRound: true);

    private RgbColor Blend(double place, bool isRound)
    {
        double low = Math.Floor(place);
        var a = _palette[isRound ? Turn((long)low) : Math.Clamp((int)low, 0, _palette.Length - 1)];
        var b = _palette[isRound ? Turn((long)low + 1) : Math.Clamp((int)low + 1, 0, _palette.Length - 1)];
        double by = Edge(place - low);
        double r = a.R + (b.R - a.R) * by, g = a.G + (b.G - a.G) * by, blue = a.B + (b.B - a.B) * by;
        // Halfway between two clear colours the plain mean is dull, so it is brought back to their strength.
        double wanted = Strength(a) + (Strength(b) - Strength(a)) * by, strongest = Math.Max(r, Math.Max(g, blue)), lift = strongest > 0 ? wanted / strongest : 1;
        return new((byte)Math.Round(r * lift), (byte)Math.Round(g * lift), (byte)Math.Round(blue * lift));
    }

    private int Turn(long number) => (int)((number % _palette.Length + _palette.Length) % _palette.Length);
    private static double Strength(RgbColor c) => Math.Max(c.R, Math.Max(c.G, c.B));

    /// <summary>Makes the way from 0 to 1 steeper around its middle.</summary>
    private double Edge(double value)
    {
        double v = Math.Clamp((value - 0.5) * _steep + 0.5, 0, 1);
        return v * v * (3 - 2 * v);
    }

    private static double Bump(double at, double middle, double half) => Math.Max(0, 1 - Math.Abs(at - middle) / half);

    private RgbColor Lit(RgbColor c, double strength)
    {
        double by = _level * Math.Clamp(strength, 0, 1);
        return new((byte)Math.Round(c.R * by), (byte)Math.Round(c.G * by), (byte)Math.Round(c.B * by));
    }

    private static uint Mix(uint a, uint b)
    {
        uint h = a * 0x9E3779B1 ^ b * 0x85EBCA77;
        h ^= h >> 15; h *= 0x2C1B3C6D; h ^= h >> 12; h *= 0x297A2D39;
        return h ^ h >> 15;
    }
}
