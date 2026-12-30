namespace OmniControl.Core.Models;

public enum RgbEffectMode
{
    // These numbers are saved both globally and per device in settings.json.
    Static = 0,
    Breathing = 1,
    ColorCycle = 2,
    Wave = 3,
    Off = 4,
    Sweep = 5,
    Pendulum = 6,
    Ripple = 7,
    Heartbeat = 8,
    Sparkles = 9,
    Duet = 10,
    Fire = 11,
    Ocean = 12,
    Aurora = 13,
    Sunset = 14
}

public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";

    public static RgbColor FromHex(string hex)
    {
        var clean = (hex ?? "").Trim().TrimStart('#');
        if (clean.Length == 6 &&
            byte.TryParse(clean[0..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(clean[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(clean[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return new RgbColor(r, g, b);
        }
        return new RgbColor(0, 180, 255);
    }
}

/// <summary>Normalised coordinates on the keyboard, in the order of the LampArray IDs.</summary>
public readonly record struct KeyLight(double X, double Y);

public sealed class RgbZoneInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string ProviderName { get; set; } = string.Empty;
    public RgbColor CurrentColor { get; set; } = new(0, 180, 255);
    public int BrightnessPercent { get; set; } = 100;
    public RgbEffectMode EffectMode { get; set; } = RgbEffectMode.Static;
    public bool SupportsSoftwareEffects { get; init; }
    public IReadOnlyList<KeyLight>? KeyLights { get; init; }
    /// <summary>How large the keyboard is; null for anything else.</summary>
    public KeyboardSize? Size { get; init; }
    /// <summary>Another program that sets the colour of the same device, if one is running.</summary>
    public string? Rival { get; set; }
}
