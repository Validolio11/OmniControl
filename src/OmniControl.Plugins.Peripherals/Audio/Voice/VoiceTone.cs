namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>
/// The output of a laptop is tuned for its small speakers, and "Stereo Mix" hears that. A quiet chord that nobody hears shows
/// how much each band is changed, and the filter takes it back.
/// </summary>
public static class VoiceTone
{
    /// <summary>The bands of the filter from here on: a voice has nothing below.</summary>
    private const int FirstBand = 2;
    private const double Loudness = 0.02;
    private static readonly double[] Beside = { -0.25, 0, 0.25 };

    private static IEnumerable<double> TonesOf(int band) => Beside.Select(b => EqFilter.BandsHz[band] * Math.Pow(2, b));
    private static IEnumerable<int> Bands => Enumerable.Range(FirstBand, EqFilter.BandsHz.Length - FirstBand);

    /// <summary>One channel of the chord.</summary>
    public static float[] Chord(int samples, int rate)
    {
        var tones = Bands.SelectMany(TonesOf).ToArray();
        // Phases that keep the peaks of the sum low.
        return Enumerable.Range(0, samples).Select(i => (float)tones.Select((hz, n) => Loudness * Math.Sin(2 * Math.PI * hz * i / rate + Math.PI * n * n / tones.Length)).Sum()).ToArray();
    }

    /// <summary>Change of level for each band in dB; null when the chord is not there.</summary>
    public static double[]? Measure(ReadOnlySpan<float> heard, int rate)
    {
        var levels = new double[EqFilter.BandsHz.Length];
        foreach (int band in Bands)
        {
            double sum = 0;
            foreach (double hz in TonesOf(band)) sum += 20 * Math.Log10(Strength(heard, hz, rate) / Loudness + 1e-9);
            levels[band] = sum / Beside.Length;
        }
        return Bands.Average(b => levels[b]) < -45 ? null : levels;
    }

    private static double Strength(ReadOnlySpan<float> sound, double hz, int rate)
    {
        double re = 0, im = 0, weight = 0;
        for (int i = 0; i < sound.Length; i++)
        {
            double window = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / sound.Length), angle = 2 * Math.PI * hz * i / rate;
            (re, im, weight) = (re + window * sound[i] * Math.Cos(angle), im + window * sound[i] * Math.Sin(angle), weight + window);
        }
        return weight == 0 ? 0 : 2 * Math.Sqrt(re * re + im * im) / weight;
    }

    /// <summary>Gains that make all bands as loud as the quietest one, and how much that one still lacks in dB. Only cuts, so nothing can clip.</summary>
    public static (double[] Gains, double MissingDb) Undo(IReadOnlyList<double> measured, int rate)
    {
        // The last band is only air, it does not decide.
        double quietest = Bands.SkipLast(1).Min(b => measured[b]);
        var wanted = measured.Select((level, b) => b < FirstBand ? 0 : Math.Min(0, quietest - level)).ToArray();
        var gains = wanted.ToArray();
        // Neighbouring bands reach into each other.
        for (int pass = 0; pass < 20; pass++)
            foreach (int b in Bands) gains[b] = Math.Clamp(gains[b] + 0.7 * (wanted[b] - EqFilter.ResponseDb(gains, EqFilter.BandsHz[b], rate)), -EqFilter.MaxGainDb, 0);
        return (gains, -quietest);
    }
}
