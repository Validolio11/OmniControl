using System.Text.Json.Serialization;

namespace OmniControl.Core.Models;

/// <summary>Scales animation time only. The devices keep their own update intervals.</summary>
public readonly record struct LightSpeed
{
    public const int Minimum = 25, Normal = 100, Maximum = 200;
    private readonly int _change;
    private readonly double _offset;

    // default(LightSpeed) and settings from earlier versions both mean normal speed.
    public int Percent => Normal + _change;

    [JsonConstructor]
    public LightSpeed(int percent) => _change = Math.Clamp(percent, Minimum, Maximum) - Normal;

    private LightSpeed(int percent, double offset) : this(percent) => _offset = offset;

    public double At(double seconds) => seconds * (Percent / 100.0) + _offset;

    // Keep the current frame when the slider moves. An offset only makes sense on this boot.
    public LightSpeed ChangeTo(int percent, double seconds)
    {
        var next = new LightSpeed(percent);
        return next.Percent == Percent ? this : new LightSpeed(next.Percent, At(seconds) - next.At(seconds));
    }
}
