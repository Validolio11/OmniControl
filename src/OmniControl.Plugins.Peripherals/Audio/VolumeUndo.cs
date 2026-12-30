namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>
/// The captured sound is already turned down by the volume of the output it comes from. That is undone here,
/// or the volume would count twice and a low one would leave almost nothing.
/// </summary>
public sealed class VolumeUndo
{
    // Sound from before a change may still be on its way. Taking the smallest recent factor makes that a short dip, never a burst.
    private readonly float[] _recent = new float[5];
    private int _next;
    private bool _isFilled;

    public float Next(float levelDb)
    {
        float factor = MathF.Pow(10, Math.Clamp(-levelDb, 0, 100) / 20);
        if (!_isFilled) { Array.Fill(_recent, factor); _isFilled = true; }
        _recent[_next] = factor;
        _next = (_next + 1) % _recent.Length;
        return _recent.Min();
    }
}
