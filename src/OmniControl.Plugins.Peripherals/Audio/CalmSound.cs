using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using OmniControl.Core.Models;

namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>
/// Psychoacoustic masking in headphones, inspired by Apple Background Sounds.
/// Generates six calibrated stereo soundscapes procedurally and ducks gently while other media plays.
/// </summary>
public sealed class CalmSound : IDisposable
{
    private const float MediaPeakThreshold = 0.008f; // ~ -42 dBFS
    private const long MediaHoldMs = 1200;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CalmNoise _noise = new();
    private readonly System.Threading.Timer _mediaWatch;
    private WasapiOut? _output;
    private MMDevice? _device;
    private long _lastMediaAt;
    private bool _disposed;

    public CalmSound() => _mediaWatch = new System.Threading.Timer(_ => PollMedia());

    /// <summary>The output it plays on; null while it is silent.</summary>
    public string? OutputId { get; private set; }
    /// <summary>From 0 to 100. Moves smoothly while it plays.</summary>
    public int Level { get => _noise.Level; set => _noise.Level = Math.Clamp(value, 0, 100); }
    /// <summary>Active psychoacoustic soundscape. Crossfades smoothly while playing.</summary>
    public CalmKind Kind { get => _noise.Kind; set => _noise.Kind = value; }
    /// <summary>Ducks the masking sound by 10 dB while other apps play audio.</summary>
    public bool DuckWithMedia
    {
        get => _noise.DuckWithMedia;
        set
        {
            _noise.DuckWithMedia = value;
            if (!value) _noise.MediaPlaying = false;
        }
    }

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
            _lastMediaAt = 0;
            _mediaWatch.Change(250, 200);
        }
        // The output went away again. The next change of the devices brings it here once more.
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or NotSupportedException) { Stop(); }
    }

    private void Stop()
    {
        try { _mediaWatch.Change(Timeout.Infinite, Timeout.Infinite); } catch (ObjectDisposedException) { }
        _noise.MediaPlaying = false;
        try { _output?.Dispose(); } catch (COMException) { }
        _device?.Dispose();
        (_output, _device, OutputId) = (null, null, null);
    }

    private void PollMedia()
    {
        if (_disposed || !_noise.DuckWithMedia || _device is not { } device) return;
        try
        {
            bool active = HasOtherActiveAudio(device);
            long now = Environment.TickCount64;
            if (active) _lastMediaAt = now;
            _noise.MediaPlaying = active || (_lastMediaAt > 0 && now - _lastMediaAt < MediaHoldMs);
        }
        catch (Exception ex) when (ex is COMException or ObjectDisposedException or InvalidOperationException)
        {
            _noise.MediaPlaying = false;
        }
    }

    private static bool HasOtherActiveAudio(MMDevice device)
    {
        var sessions = device.AudioSessionManager?.Sessions;
        if (sessions == null) return false;
        uint self = (uint)Environment.ProcessId;
        for (int i = 0; i < sessions.Count; i++)
        {
            using var session = sessions[i];
            if (session.State != AudioSessionState.AudioSessionStateActive) continue;
            if (session.GetProcessID == self) continue;
            if (session.AudioMeterInformation.MasterPeakValue > MediaPeakThreshold) return true;
        }
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        bool hasGate = _gate.Wait(2000);
        _disposed = true;
        _mediaWatch.Dispose();
        Task.Run(Stop).Wait(2000);
        if (hasGate) _gate.Dispose();
    }
}

/// <summary>
/// Procedural stereo psychoacoustic masker with six Apple-inspired soundscapes:
/// Balanced, Dark, Bright, Rain, Ocean, and Stream.
/// All soundscapes are RMS-calibrated to the same safe loudness curve, feature a gentle Fletcher-Munson
/// ear-canal presence dip to prevent listening fatigue, crossfade smoothly without clicks, and duck gently under media.
/// </summary>
public sealed class CalmNoise : ISampleProvider
{
    /// <summary>Loudness at the full level: -24 dBFS RMS, never harsh.</summary>
    public const double Loudest = 0.063;
    /// <summary>-10 dB ducking multiplier while music, video, or a game plays.</summary>
    public const double DuckFactor = 0.316227766;
    private const int Rate = 48000;

    // 45 Hz 1-pole high-pass removes sub-bass ear pressure and DC drift.
    private const double SubHpAlpha = 0.00587;
    // Biquad peaking filter: -2.5 dB at 3000 Hz, Q = 1.0 (48 kHz) — reduces ear-canal resonance fatigue.
    private const double DipB0 = 0.9735174, DipB1 = -1.7037381, DipB2 = 0.7889085, DipA1 = -1.7037381, DipA2 = 0.7624259;

    private readonly Random _random = new();

    // Per-ear pink & filter states.
    private readonly double[,] _pink = new double[2, 6];
    private readonly double[] _subHp = new double[2];
    private readonly double[] _balancedLp = new double[2];
    private readonly double[] _darkLp1 = new double[2], _darkLp2 = new double[2];
    private readonly double[] _brightHp = new double[2], _brightLp = new double[2];
    private readonly double[] _rainHp = new double[2], _rainLp = new double[2], _rainBedLp = new double[2];
    private readonly double[] _oceanWashLp = new double[2], _oceanCrestLp = new double[2], _oceanFoamHp = new double[2];
    private readonly double[] _streamHp = new double[2], _streamLp = new double[2];

    // Rain micro-droplets: 2 overlapping damped resonators per ear for organic texture.
    private readonly double[,] _dropEnv = new double[2, 2], _dropDecay = new double[2, 2];
    private readonly double[,] _dropPhase = new double[2, 2], _dropStep = new double[2, 2];

    // Stream babbling resonant bandpass states (2 formants per ear).
    private readonly double[,] _bpLow = new double[2, 2], _bpBand = new double[2, 2];
    private readonly double[,] _bpFreq = new double[2, 2], _bpTarget = new double[2, 2];

    // Psychoacoustic presence dip biquad state (shared output stage per ear).
    private readonly double[] _dipZ1 = new double[2], _dipZ2 = new double[2];

    // Slow organic modulation phases (never repeating identically).
    private double _modPhase1, _modPhase2, _oceanPhaseL, _oceanPhaseR;
    private int _streamDriftTick;

    // Crossfade & gain envelopes.
    private CalmKind _currentKind = CalmKind.Balanced;
    private CalmKind _previousKind = CalmKind.Balanced;
    private double _crossfade = 1.0;
    private double _now;
    private double _duck = 1.0;

    private volatile int _level = 35;
    private volatile int _wantedKind = (int)CalmKind.Balanced;
    private volatile bool _duckWithMedia = true;
    private volatile bool _mediaPlaying;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);
    public int Level { get => _level; set => _level = Math.Clamp(value, 0, 100); }
    public CalmKind Kind
    {
        get => (CalmKind)_wantedKind;
        set => _wantedKind = Enum.IsDefined(value) ? (int)value : (int)CalmKind.Balanced;
    }
    public bool DuckWithMedia { get => _duckWithMedia; set => _duckWithMedia = value; }
    public bool MediaPlaying { get => _mediaPlaying; set => _mediaPlaying = value; }

    public CalmNoise()
    {
        // Slightly offset stereo phases for natural spatial width.
        _oceanPhaseR = 0.42;
        for (int ear = 0; ear < 2; ear++)
        {
            _bpFreq[ear, 0] = _bpTarget[ear, 0] = 750;
            _bpFreq[ear, 1] = _bpTarget[ear, 1] = 1550;
        }
    }

    /// <summary>Starts from silence.</summary>
    public void Begin()
    {
        _now = 0;
        _duck = 1.0;
        _currentKind = _previousKind = (CalmKind)_wantedKind;
        _crossfade = 1.0;
    }

    public int Read(float[] buffer, int offset, int count)
    {
        // Quadratic perceptual loudness curve.
        double target = Loudest * _level * _level / 10000.0;
        double duckTarget = _duckWithMedia && _mediaPlaying ? DuckFactor : 1.0;
        double levelStep = 1.0 / (Rate * 0.5);
        double duckRate = duckTarget < _duck ? 1.0 / (Rate * 0.35) : 1.0 / (Rate * 2.0);
        double fadeStep = 1.0 / (Rate * 0.4);

        var wanted = (CalmKind)_wantedKind;
        if (wanted != _currentKind)
        {
            _previousKind = _currentKind;
            _currentKind = wanted;
            _crossfade = 0.0;
        }

        for (int i = 0; i + 1 < count; i += 2)
        {
            _now += (target - _now) * levelStep;
            _duck += (duckTarget - _duck) * duckRate;
            if (_crossfade < 1.0) _crossfade = Math.Min(1.0, _crossfade + fadeStep);

            AdvanceModulators();
            double gain = _now * _duck;

            for (int ear = 0; ear < 2; ear++)
            {
                double white = _random.NextDouble() * 2.0 - 1.0;
                double pink = NextPink(ear, white);
                // Remove sub-bass ear pressure (<45 Hz) from base pink noise.
                _subHp[ear] += SubHpAlpha * (pink - _subHp[ear]);
                double cleanPink = pink - _subHp[ear];

                double sample = SampleKind(_currentKind, ear, white, cleanPink);
                if (_crossfade < 1.0)
                {
                    double old = SampleKind(_previousKind, ear, white, cleanPink);
                    // Equal-power crossfade prevents volume dip mid-switch.
                    double angle = _crossfade * (Math.PI * 0.5);
                    sample = old * Math.Cos(angle) + sample * Math.Sin(angle);
                }

                // Apply gentle 3 kHz ear-canal dip to prevent fatigue on long sessions.
                sample = ApplyPresenceDip(ear, sample) * gain;
                // Soft limiter ensures zero harsh clipping even on rare peaks.
                buffer[offset + i + ear] = (float)(0.5 * Math.Tanh(sample / 0.5));
            }
        }
        return count;
    }

    private void AdvanceModulators()
    {
        _modPhase1 += 2.0 * Math.PI * 0.053 / Rate;
        _modPhase2 += 2.0 * Math.PI * 0.031 / Rate;
        if (_modPhase1 > 2.0 * Math.PI) _modPhase1 -= 2.0 * Math.PI;
        if (_modPhase2 > 2.0 * Math.PI) _modPhase2 -= 2.0 * Math.PI;

        // Asymmetric slowly drifting ocean wave period (~9.5 to 12.5 seconds).
        double waveHz = 0.088 + 0.014 * Math.Sin(_modPhase2);
        _oceanPhaseL += 2.0 * Math.PI * waveHz / Rate;
        _oceanPhaseR += 2.0 * Math.PI * (waveHz * 0.97) / Rate;
        if (_oceanPhaseL > 2.0 * Math.PI) _oceanPhaseL -= 2.0 * Math.PI;
        if (_oceanPhaseR > 2.0 * Math.PI) _oceanPhaseR -= 2.0 * Math.PI;

        if (++_streamDriftTick >= 4800) // every 100 ms pick new gentle bubble targets
        {
            _streamDriftTick = 0;
            for (int ear = 0; ear < 2; ear++)
            {
                _bpTarget[ear, 0] = 520 + _random.NextDouble() * 780;
                _bpTarget[ear, 1] = 1150 + _random.NextDouble() * 1250;
            }
        }
    }

    private double SampleKind(CalmKind kind, int ear, double white, double pink) => kind switch
    {
        CalmKind.Balanced => SampleBalanced(ear, pink),
        CalmKind.Dark => SampleDark(ear, pink),
        CalmKind.Bright => SampleBright(ear, white, pink),
        CalmKind.Rain => SampleRain(ear, white, pink),
        CalmKind.Ocean => SampleOcean(ear, white, pink),
        CalmKind.Stream => SampleStream(ear, white, pink),
        _ => SampleBalanced(ear, pink)
    };

    /// <summary>Apple Balanced Noise: smooth -3 dB/oct pink noise rolling off gently above ~4.5 kHz.</summary>
    private double SampleBalanced(int ear, double pink)
    {
        _balancedLp[ear] += 0.46 * (pink - _balancedLp[ear]);
        return _balancedLp[ear] * 0.80;
    }

    /// <summary>Apple Dark Noise: deep warm -6 dB/oct masking ideal for fan rumble and low hum.</summary>
    private double SampleDark(int ear, double pink)
    {
        _darkLp1[ear] += 0.085 * (pink - _darkLp1[ear]);
        _darkLp2[ear] += 0.14 * (_darkLp1[ear] - _darkLp2[ear]);
        return _darkLp2[ear] * 1.15;
    }

    /// <summary>Apple Bright Noise: crisp upper-mid masking for keyboard clicks, chatter, and fan whistle.</summary>
    private double SampleBright(int ear, double white, double pink)
    {
        double mix = pink * 0.58 + white * 0.52;
        _brightHp[ear] += 0.014 * (mix - _brightHp[ear]);
        double hp = mix - _brightHp[ear];
        _brightLp[ear] += 0.68 * (hp - _brightLp[ear]);
        return _brightLp[ear] * 1.27;
    }

    /// <summary>Apple Rain: velvet rain canopy + warm distant shower + delicate Poisson stereo droplets.</summary>
    private double SampleRain(int ear, double white, double pink)
    {
        // Canopy (~140 Hz – 3.8 kHz) with gentle organic drift.
        _rainHp[ear] += 0.018 * (pink - _rainHp[ear]);
        double canopy = pink - _rainHp[ear];
        _rainLp[ear] += 0.40 * (canopy - _rainLp[ear]);
        _rainBedLp[ear] += 0.12 * (pink - _rainBedLp[ear]);

        double drift = 1.0 + 0.07 * Math.Sin(_modPhase1 + ear * 1.1) + 0.04 * Math.Cos(_modPhase2);
        double bed = (_rainLp[ear] * 0.72 + _rainBedLp[ear] * 0.45) * drift;

        // Delicate micro-droplets (~16 drops/sec per ear, cubic amplitude distribution).
        double drops = 0;
        for (int slot = 0; slot < 2; slot++)
        {
            if (_dropEnv[ear, slot] < 0.002 && _random.NextDouble() < 0.00018)
            {
                double u = _random.NextDouble();
                _dropEnv[ear, slot] = (0.15 + 0.85 * u * u * u) * 0.55;
                _dropDecay[ear, slot] = 0.9965 + _random.NextDouble() * 0.0025; // ~8–25 ms decay
                _dropPhase[ear, slot] = 0;
                _dropStep[ear, slot] = 2.0 * Math.PI * (1200 + _random.NextDouble() * 2200) / Rate;
            }
            if (_dropEnv[ear, slot] > 0.001)
            {
                _dropPhase[ear, slot] += _dropStep[ear, slot];
                // Blend tone with noise burst so droplets sound soft like water, never like beeps.
                drops += (Math.Sin(_dropPhase[ear, slot]) * 0.35 + white * 0.65) * _dropEnv[ear, slot];
                _dropEnv[ear, slot] *= _dropDecay[ear, slot];
            }
        }
        return (bed + drops * 0.45) * 0.92;
    }

    /// <summary>Apple Ocean: continuous deep surf bed + rolling asynchronous stereo waves with dynamic foam crest.</summary>
    private double SampleOcean(int ear, double white, double pink)
    {
        double phase = ear == 0 ? _oceanPhaseL : _oceanPhaseR;
        // Asymmetric swell: gentle build, foamy crest, slow recede.
        double swell = Math.Pow(0.5 - 0.5 * Math.Cos(phase), 1.65);

        // Always-on warm surf wash so quiet valleys never expose fan noise.
        _oceanWashLp[ear] += 0.075 * (pink - _oceanWashLp[ear]);

        // Wave crest opens the low-pass filter smoothly from ~300 Hz to ~2.4 kHz.
        double crestAlpha = 0.045 + 0.32 * swell;
        _oceanCrestLp[ear] += crestAlpha * (pink - _oceanCrestLp[ear]);

        // Subtle high-frequency foam shimmer on crests only.
        _oceanFoamHp[ear] += 0.12 * (white - _oceanFoamHp[ear]);
        double foam = (white - _oceanFoamHp[ear]) * swell * swell * 0.12;

        return (_oceanWashLp[ear] * 0.85 + _oceanCrestLp[ear] * (0.35 + 0.85 * swell) + foam) * 0.65;
    }

    /// <summary>Apple Stream: flowing mid-band water bed + gently shifting resonant babbling formants.</summary>
    private double SampleStream(int ear, double white, double pink)
    {
        _streamHp[ear] += 0.022 * (pink - _streamHp[ear]);
        double mid = pink - _streamHp[ear];
        _streamLp[ear] += 0.34 * (mid - _streamLp[ear]);

        double flow = 1.0 + 0.08 * Math.Sin(_modPhase1 * 2.6 + ear * 1.4);
        double babble = 0;
        for (int b = 0; b < 2; b++)
        {
            _bpFreq[ear, b] += (_bpTarget[ear, b] - _bpFreq[ear, b]) * 0.0004;
            double f = 2.0 * Math.Sin(Math.PI * _bpFreq[ear, b] / Rate);
            const double q = 0.24; // moderate damping: soft water resonance, no whistling
            double input = white * 0.35 + mid * 0.65;
            _bpLow[ear, b] += f * _bpBand[ear, b];
            double high = input - _bpLow[ear, b] - q * _bpBand[ear, b];
            _bpBand[ear, b] += f * high;
            babble += _bpBand[ear, b];
        }

        return (_streamLp[ear] * 0.88 * flow + babble * 0.22) * 0.96;
    }

    // Paul Kellet's 6-pole pink noise filter (-3 dB/oct within 0.5 dB).
    private double NextPink(int ear, double white)
    {
        _pink[ear, 0] = 0.99886 * _pink[ear, 0] + white * 0.0555179;
        _pink[ear, 1] = 0.99332 * _pink[ear, 1] + white * 0.0750759;
        _pink[ear, 2] = 0.96900 * _pink[ear, 2] + white * 0.1538520;
        _pink[ear, 3] = 0.86650 * _pink[ear, 3] + white * 0.3104856;
        _pink[ear, 4] = 0.55000 * _pink[ear, 4] + white * 0.5329522;
        double pink = _pink[ear, 0] + _pink[ear, 1] + _pink[ear, 2] + _pink[ear, 3] + _pink[ear, 4] + _pink[ear, 5] + white * 0.5362;
        _pink[ear, 5] = white * 0.115926;
        return pink;
    }

    private double ApplyPresenceDip(int ear, double x)
    {
        double y = DipB0 * x + _dipZ1[ear];
        _dipZ1[ear] = DipB1 * x - DipA1 * y + _dipZ2[ear];
        _dipZ2[ear] = DipB2 * x - DipA2 * y;
        return y;
    }
}
