using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using OmniControl.Core.Services;
using OmniControl.Plugins.Peripherals;
using OmniControl.Plugins.Peripherals.Audio;
using Xunit;

namespace OmniControl.Tests.Reliability;

/// <summary>The microphone without noise: everything that can be tried without sound devices.</summary>
[Collection("settings folder")]
public sealed class VoiceTests
{
    [Theory]
    [InlineData("Stereo Mix (Realtek(R) Audio)", true)]
    [InlineData("Стерео мікшер (Realtek(R) Audio)", true)]
    [InlineData("Microphone Array (Intel® Smart Sound Technology)", false)]
    [InlineData("Headset (SteelSeries Arctis Nova 5X)", false)]
    [InlineData("", false)]
    public void Mix_IsToldFromAMicrophone(string name, bool expected) => Assert.Equal(expected, VoiceCleaner.IsMix(name));

    [Fact]
    public void Mix_AndTheOutputOfTheSameCard_BelongTogether()
    {
        Assert.Equal(VoiceCleaner.CardOf("Stereo Mix (Realtek(R) Audio)"), VoiceCleaner.CardOf("Speakers (Realtek(R) Audio)"));
        Assert.NotEqual(VoiceCleaner.CardOf("Stereo Mix (Realtek(R) Audio)"), VoiceCleaner.CardOf("M27UA (NVIDIA High Definition Audio)"));
    }

    /// <summary>The card of the AORUS 16X as it was measured: the voice loses its middle by up to 10 dB.</summary>
    [Fact]
    public void Tone_OfTheCard_IsTakenBack()
    {
        var card = new double[] { 0, 0, -4, -6, -8, -11, -11, -10, -6, -1 };
        float[] Through(float[] sound)
        {
            var both = sound.SelectMany(s => new[] { s, s }).ToArray();
            var filter = new EqFilter(VoiceNet.Rate);
            filter.SetGains(card);
            for (int i = 0; i < both.Length; i += 960) filter.Process(both.AsSpan(i, Math.Min(960, both.Length - i)));
            return both.Where((_, i) => i % 2 == 0).ToArray();
        }
        var heard = Through(VoiceTone.Chord(VoiceNet.Rate * 6 / 10, VoiceNet.Rate));
        var levels = VoiceTone.Measure(heard.AsSpan(heard.Length - VoiceNet.Rate / 4), VoiceNet.Rate)!;
        var (gains, missing) = VoiceTone.Undo(levels, VoiceNet.Rate);
        Assert.All(gains, g => Assert.InRange(g, -EqFilter.MaxGainDb, 0)); // a boost could clip
        for (int b = 2; b < 9; b++) Assert.InRange(EqFilter.ResponseDb(card, EqFilter.BandsHz[b], VoiceNet.Rate) + EqFilter.ResponseDb(gains, EqFilter.BandsHz[b], VoiceNet.Rate) + missing, -2.5, 2.5);
    }

    [Fact]
    public void Tone_ThatIsNotHeard_IsNoTone()
    {
        Assert.Null(VoiceTone.Measure(new float[VoiceNet.Rate / 4], VoiceNet.Rate));
        Assert.True(VoiceTone.Chord(VoiceNet.Rate, VoiceNet.Rate).Max(Math.Abs) < 0.5f);
    }

    [Fact]
    public void Net_SilencesFansAndGivesBackAsMuchAsItGot()
    {
        using var net = new VoiceNet();
        var random = new Random(1);
        float[] step = new float[VoiceNet.Step], cleaned = new float[VoiceNet.Step * 4];
        double before = 0, after = 0;
        int given = 0;
        for (int n = 0; n < 200; n++)
        {
            for (int i = 0; i < step.Length; i++) step[i] = (float)(0.05 * (random.NextDouble() * 2 - 1) + 0.03 * Math.Sin(2 * Math.PI * 187 * (n * step.Length + i) / VoiceNet.Rate));
            int count = net.Clean(step, cleaned);
            given += count;
            if (n < 100) continue;
            before += step.Sum(s => s * s);
            after += cleaned.Take(count).Sum(s => s * s);
        }
        Assert.InRange(given, VoiceNet.Step * 198, VoiceNet.Step * 200);
        Assert.True(10 * Math.Log10(before / (after + 1e-12)) > 30);
    }

    [Theory]
    [InlineData(false, VoiceState.Failed, false)] // switched off is no problem
    [InlineData(true, VoiceState.On, false)]
    [InlineData(true, VoiceState.OutputInUse, true)]
    [InlineData(true, VoiceState.NoMix, true)]
    [InlineData(true, VoiceState.Failed, true)]
    public void Window_SaysWhyTheVoiceIsNotClean(bool isWanted, VoiceState state, bool hasProblem)
    {
        var settings = new SettingsService();
        settings.Current.CleanVoice = isWanted;
        var vm = Sandbox.Window(("_settingsService", settings), ("_audioPlugin", new AudioAndEqPlugin()), ("_voiceState", state));
        Assert.Equal(hasProblem, vm.HasVoiceProblem);
    }

    [Fact]
    public void Window_AMixThatWasInTheQueue_LeavesIt()
    {
        var settings = new SettingsService();
        settings.Current.SoundMicrophones = new() { new("mic", "Microphone (USB)"), new("mix", "Stereo Mix (Realtek(R) Audio)") };
        var vm = Sandbox.Window(("_settingsService", settings), ("_audioPlugin", new AudioAndEqPlugin()), ("_sounds", Array.Empty<AudioEndpointInfo>()));
        typeof(MainViewModel).GetMethod("LearnSound", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(vm, null);
        Assert.Equal("mic", Assert.Single(settings.Current.SoundMicrophones).Id);
    }

    [Fact]
    public async Task Cleaner_WithoutAMicrophone_ChangesNothing()
    {
        using var cleaner = new VoiceCleaner();
        Assert.Equal(VoiceState.Off, await cleaner.FollowAsync(null));
        Assert.Null(cleaner.CarrierId);
    }
}
