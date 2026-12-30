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
