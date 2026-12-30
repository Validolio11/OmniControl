namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>
/// Holds stereo frames between two devices. Their clocks never match exactly, so reading can run slightly
/// faster or slower than writing. Used from one thread.
/// </summary>
public sealed class StereoRing(int capacityPowerOfTwo)
{
    private readonly float[] _data = new float[capacityPowerOfTwo * 2];
    private readonly int _mask = capacityPowerOfTwo - 1;
    private long _write, _floor;
    private double _read;

    /// <summary>Frames ready to be read. Three are kept back for the interpolation.</summary>
    public int Available => (int)Math.Max(0, _write - (long)_read - 3);

    public void Clear() => (_read, _floor) = (_write, _write);

    public void Write(ReadOnlySpan<float> frames)
    {
        for (int i = 0; i + 1 < frames.Length; i += 2, _write++)
        {
            int at = (int)(_write & _mask) * 2;
            _data[at] = frames[i];
            _data[at + 1] = frames[i + 1];
        }
        if (_write - (long)_read > _mask - 4) _read = _write - _mask / 2;
    }

    public void Skip(int frames) => _read = Math.Min(_write, _read + Math.Max(0, frames));

    /// <summary>Fills the target and returns how many frames were real; the rest is silence.</summary>
    public int Read(Span<float> target, double ratio)
    {
        int frames = target.Length / 2, done = 0;
        for (; done < frames && _write - (long)_read > 3; done++, _read += ratio)
        {
            long at = (long)_read;
            float t = (float)(_read - at);
            for (int c = 0; c < 2; c++)
            {
                float p0 = At(at - 1, c), p1 = At(at, c), p2 = At(at + 1, c), p3 = At(at + 2, c);
                target[done * 2 + c] = p1 + 0.5f * t * (p2 - p0 + t * (2 * p0 - 5 * p1 + 4 * p2 - p3 + t * (3 * (p1 - p2) + p3 - p0)));
            }
        }
        target[(done * 2)..].Clear();
        return done;
    }

    private float At(long frame, int channel) => frame < _floor ? 0 : _data[(int)(frame & _mask) * 2 + channel];
}
