using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>
/// A soft even sound that covers the hum and the clicks around the user. It does not take them away: headphones without
/// microphones at the ears cannot do that.
/// </summary>
public sealed class CalmSound : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CalmNoise _noise = new();
    private WasapiOut? _output;
    private MMDevice? _device;
    private bool _disposed;

    /// <summary>The output it plays on; null while it is silent.</summary>
    public string? OutputId { get; private set; }
    /// <summary>From 0 to 100. Moves smoothly while it plays.</summary>
    public int Level { get => _noise.Level; set => _noise.Level = Math.Clamp(value, 0, 100); }

    /// <summary>Plays on this output, or stops when there is none.</summary>
    public async Task FollowAsync(string? outputId)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            await Task.Run(() =>
            {
                if (outputId == OutputId && (outputId == null || _output?.PlaybackState == PlaybackState.Playing)) return;
                Stop();
                if (outputId != null) Start(outputId);
            }).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private void Start(string outputId)
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            _device = devices.GetDevice(outputId);
            _output = new WasapiOut(_device, AudioClientShareMode.Shared, true, 100);
            _noise.Begin();
            _output.Init(_noise.ToWaveProvider());
            _output.Play();
            OutputId = outputId;
        }
        // The output went away again. The next change of the devices brings it here once more.
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or NotSupportedException) { Stop(); }
    }

    private void Stop()
    {
        try { _output?.Dispose(); } catch (COMException) { }
        _device?.Dispose();
        (_output, _device, OutputId) = (null, null, null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        bool hasGate = _gate.Wait(2000);
        _disposed = true;
        Task.Run(Stop).Wait(2000);
        if (hasGate) _gate.Dispose();
    }
}

/// <summary>Noise that falls by 3 dB per octave, like steady rain, without the harsh top. Each ear gets its own, so it stands around the head and not inside it.</summary>
public sealed class CalmNoise : ISampleProvider
{
    /// <summary>Loudness at the full level: -24 dB, never more, whatever is set.</summary>
    public const double Loudest = 0.063;
    private const int Rate = 48000;

    private readonly Random _random = new();
    private readonly double[,] _pink = new double[2, 6];
    private readonly double[] _soft = new double[2];
    private double _now;
    private volatile int _level = 35;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);
    public int Level { get => _level; set => _level = value; }

    /// <summary>Starts from silence.</summary>
    public void Begin() => _now = 0;

    public int Read(float[] buffer, int offset, int count)
    {
        // The ear hears steps of a square as even.
        double target = Loudest * _level * _level / 10000.0;
        for (int i = 0; i + 1 < count; i += 2)
        {
            _now += (target - _now) / (Rate * 0.5);
            for (int ear = 0; ear < 2; ear++) buffer[offset + i + ear] = (float)Math.Clamp(Next(ear) * _now, -0.5, 0.5);
        }
        return count;
    }

    // The filter of Paul Kellet, within half a decibel of 3 dB per octave.
    private double Next(int ear)
    {
        double white = _random.NextDouble() * 2 - 1;
        _pink[ear, 0] = 0.99886 * _pink[ear, 0] + white * 0.0555179;
        _pink[ear, 1] = 0.99332 * _pink[ear, 1] + white * 0.0750759;
        _pink[ear, 2] = 0.96900 * _pink[ear, 2] + white * 0.1538520;
        _pink[ear, 3] = 0.86650 * _pink[ear, 3] + white * 0.3104856;
        _pink[ear, 4] = 0.55000 * _pink[ear, 4] + white * 0.5329522;
        double pink = _pink[ear, 0] + _pink[ear, 1] + _pink[ear, 2] + _pink[ear, 3] + _pink[ear, 4] + _pink[ear, 5] + white * 0.5362;
        _pink[ear, 5] = white * 0.115926;
        // Above 5 kHz it falls faster: hiss tires.
        _soft[ear] += 0.48 * (pink - _soft[ear]);
        return _soft[ear] * Scale;
    }

    /// <summary>Makes the sound before the level as loud as 1.</summary>
    private const double Scale = 0.72;
}
