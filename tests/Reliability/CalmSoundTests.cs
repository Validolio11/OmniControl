using OmniControl.Core.Models;
using OmniControl.Plugins.Peripherals.Audio;
using Xunit;

namespace OmniControl.Tests.Reliability;

/// <summary>The sound that covers the noise around must never hurt.</summary>
public sealed class CalmSoundTests
{
    private static float[] Play(CalmNoise noise, double seconds)
    {
        var sound = new float[(int)(seconds * 48000) * 2];
        for (int i = 0; i < sound.Length; i += 960) noise.Read(sound, i, Math.Min(960, sound.Length - i));
        return sound;
    }
    private static double Db(IEnumerable<float> sound) => 10 * Math.Log10(sound.Average(s => (double)s * s) + 1e-20);

    public static TheoryData<CalmKind> AllKinds => new()
    {
        CalmKind.Balanced, CalmKind.Dark, CalmKind.Bright, CalmKind.Rain, CalmKind.Ocean, CalmKind.Stream
    };

    [Theory]
    [InlineData(100, -24)] [InlineData(50, -36)] [InlineData(35, -42.2)]
    public void Loudness_IsWhatTheSliderSays(int level, double expected)
    {
        var noise = new CalmNoise { Level = level };
        noise.Begin();
        Play(noise, 4);
        var sound = Play(noise, 3);
        Assert.InRange(Db(sound), expected - 1.5, expected + 1.5);
        Assert.True(sound.Max(Math.Abs) < 0.5);
    }

    [Theory, MemberData(nameof(AllKinds))]
    public void EverySoundscape_IsCalibratedSafeAndDecorrelated(CalmKind kind)
    {
        var noise = new CalmNoise { Level = 100, Kind = kind };
        noise.Begin();
        Play(noise, 3);
        // Ocean waves span ~10-12 seconds; sample 12s for stable RMS across full swell cycle.
        var sound = Play(noise, kind == CalmKind.Ocean ? 12 : 3);
        double db = Db(sound);
        Assert.InRange(db, -25.8, -22.2);
        Assert.All(sound, s => Assert.True(float.IsFinite(s) && Math.Abs(s) < 0.5f));

        double both = 0, left = 0, right = 0;
        for (int i = 0; i < sound.Length; i += 2)
            (both, left, right) = (both + sound[i] * sound[i + 1], left + sound[i] * sound[i], right + sound[i + 1] * sound[i + 1]);
        Assert.InRange(both / Math.Sqrt(left * right), -0.2, 0.2);
    }

    [Fact]
    public void DarkAndBright_HaveDistinctSpectralTilt()
    {
        static double HighFrequencyShare(CalmKind kind)
        {
            var noise = new CalmNoise { Level = 100, Kind = kind };
            noise.Begin();
            Play(noise, 2);
            var sound = Play(noise, 2);
            double diffEnergy = 0, totalEnergy = 0;
            for (int i = 2; i < sound.Length; i += 2)
            {
                double d = sound[i] - sound[i - 2];
                diffEnergy += d * d;
                totalEnergy += sound[i] * sound[i];
            }
            return diffEnergy / totalEnergy;
        }

        double dark = HighFrequencyShare(CalmKind.Dark);
        double balanced = HighFrequencyShare(CalmKind.Balanced);
        double bright = HighFrequencyShare(CalmKind.Bright);
        Assert.True(dark < balanced && balanced < bright, $"Expected dark ({dark:F3}) < balanced ({balanced:F3}) < bright ({bright:F3})");
    }

    [Fact]
    public void SwitchingKind_CrossfadesWithoutClicks()
    {
        var noise = new CalmNoise { Level = 100, Kind = CalmKind.Dark };
        noise.Begin();
        Play(noise, 2);
        noise.Kind = CalmKind.Bright;
        var transition = Play(noise, 0.6);
        float maxStep = 0;
        for (int i = 2; i < transition.Length; i += 2)
            maxStep = Math.Max(maxStep, Math.Abs(transition[i] - transition[i - 2]));
        Assert.True(maxStep < 0.25f, $"Unexpected click during crossfade: max sample step = {maxStep}");
    }

    [Fact]
    public void MediaDucking_AttenuatesByTenDbAndRecoversSmoothly()
    {
        var noise = new CalmNoise { Level = 100, Kind = CalmKind.Balanced, DuckWithMedia = true };
        noise.Begin();
        Play(noise, 3);
        double fullDb = Db(Play(noise, 1));

        noise.MediaPlaying = true;
        Play(noise, 2.5);
        double duckedDb = Db(Play(noise, 1));
        Assert.InRange(fullDb - duckedDb, 8.5, 11.5);

        noise.MediaPlaying = false;
        Play(noise, 10);
        double restoredDb = Db(Play(noise, 1));
        Assert.InRange(Math.Abs(restoredDb - fullDb), 0, 1.5);
    }

    [Fact]
    public void Start_ComesOutOfSilence_AndZeroIsSilence()
    {
        var noise = new CalmNoise { Level = 100 };
        noise.Begin();
        Assert.True(Db(Play(noise, 0.02)) < -45);
        noise.Level = 0;
        Play(noise, 8);
        Assert.True(Db(Play(noise, 0.5)) < -90);
    }

    [Fact]
    public void Ears_HearDifferentNoise()
    {
        var noise = new CalmNoise { Level = 100 };
        Play(noise, 2);
        var sound = Play(noise, 2);
        double both = 0, left = 0, right = 0;
        for (int i = 0; i < sound.Length; i += 2) (both, left, right) = (both + sound[i] * sound[i + 1], left + sound[i] * sound[i], right + sound[i + 1] * sound[i + 1]);
        Assert.InRange(both / Math.Sqrt(left * right), -0.2, 0.2);
    }
}
