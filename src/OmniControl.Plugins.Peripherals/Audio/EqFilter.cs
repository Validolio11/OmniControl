namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>Ten-band equalizer for interleaved stereo. Moves to new gains gradually, so a change never clicks.</summary>
public sealed class EqFilter
{
    public static readonly int[] BandsHz = { 32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };
    public const double MaxGainDb = 12;
    private const double Q = 1.41, StepDb = 0.6;

    private readonly int _rate;
    private readonly double[] _now = new double[BandsHz.Length];
    private volatile double[] _target = new double[BandsHz.Length];
    private readonly Section[] _sections = new Section[BandsHz.Length];
    private double _preamp = 1;

    public EqFilter(int sampleRate) => _rate = sampleRate;

    private struct Section
    {
        public bool Active;
        public double B0, B1, B2, A1, A2;
        public double L1, L2, R1, R2;
    }

    /// <summary>May be called from any thread.</summary>
    public void SetGains(IReadOnlyList<double> gains)
        => _target = BandsHz.Select((_, i) => Math.Clamp(gains.ElementAtOrDefault(i), -MaxGainDb, MaxGainDb)).ToArray();

    public void Process(Span<float> samples)
    {
        double from = _preamp;
        if (Advance()) _preamp = Preamp(_now, _rate);
        double step = (_preamp - from) / Math.Max(1, samples.Length / 2), gain = from;

        for (int i = 0; i + 1 < samples.Length; i += 2)
        {
            gain += step;
            samples[i] = (float)(samples[i] * gain);
            samples[i + 1] = (float)(samples[i + 1] * gain);
        }
        for (int b = 0; b < _sections.Length; b++)
        {
            if (!_sections[b].Active) continue;
            var s = _sections[b];
            for (int i = 0; i + 1 < samples.Length; i += 2)
            {
                double x = samples[i], y = s.B0 * x + s.L1;
                s.L1 = s.B1 * x - s.A1 * y + s.L2;
                s.L2 = s.B2 * x - s.A2 * y;
                samples[i] = (float)y;
                x = samples[i + 1];
                y = s.B0 * x + s.R1;
                s.R1 = s.B1 * x - s.A1 * y + s.R2;
                s.R2 = s.B2 * x - s.A2 * y;
                samples[i + 1] = (float)y;
            }
            _sections[b] = s;
        }
        // The preamp leaves room for every boost; this only catches peaks that the phase shift adds.
        for (int i = 0; i < samples.Length; i++) samples[i] = Math.Clamp(samples[i], -1f, 1f);
    }

    private bool Advance()
    {
        var target = _target;
        bool moved = false;
        for (int b = 0; b < _now.Length; b++)
        {
            double gap = target[b] - _now[b];
            if (gap == 0) continue;
            _now[b] = Math.Abs(gap) <= StepDb ? target[b] : _now[b] + Math.Sign(gap) * StepDb;
            moved = true;
            var (b0, b1, b2, a1, a2) = Peak(BandsHz[b], _now[b], _rate);
            ref var s = ref _sections[b];
            (s.B0, s.B1, s.B2, s.A1, s.A2) = (b0, b1, b2, a1, a2);
            s.Active = _now[b] != 0 && BandsHz[b] < _rate * 0.45;
            if (!s.Active) s.L1 = s.L2 = s.R1 = s.R2 = 0;
        }
        return moved;
    }

    private static (double B0, double B1, double B2, double A1, double A2) Peak(double hz, double db, int rate)
    {
        double a = Math.Pow(10, db / 40), w = 2 * Math.PI * hz / rate, alpha = Math.Sin(w) / (2 * Q), cos = Math.Cos(w), a0 = 1 + alpha / a;
        return ((1 + alpha * a) / a0, -2 * cos / a0, (1 - alpha * a) / a0, -2 * cos / a0, (1 - alpha / a) / a0);
    }

    /// <summary>Level change of all bands together at one frequency, in dB, before the preamp.</summary>
    public static double ResponseDb(IReadOnlyList<double> gains, double hz, int rate)
    {
        double w = 2 * Math.PI * hz / rate, db = 0;
        var z = System.Numerics.Complex.FromPolarCoordinates(1, -w);
        for (int i = 0; i < BandsHz.Length; i++)
        {
            if (gains[i] == 0 || BandsHz[i] >= rate * 0.45) continue;
            var (b0, b1, b2, a1, a2) = Peak(BandsHz[i], gains[i], rate);
            db += 20 * Math.Log10(((b0 + b1 * z + b2 * z * z) / (1 + a1 * z + a2 * z * z)).Magnitude);
        }
        return db;
    }

    /// <summary>Lowers everything by the highest peak of the curve, so a boost cannot clip.</summary>
    public static double Preamp(IReadOnlyList<double> gains, int rate)
    {
        double peak = 0;
        for (double hz = 20; hz < Math.Min(20000, rate * 0.49); hz *= 1.02) peak = Math.Max(peak, ResponseDb(gains, hz, rate));
        return peak == 0 ? 1 : Math.Pow(10, -(peak + 0.05) / 20);
    }
}
