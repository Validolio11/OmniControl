using System.Text.Json;
using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using Xunit;

namespace OmniControl.Tests;

public class LightSpeedTests
{
    [Theory]
    [InlineData(-1, 25)]
    [InlineData(25, 25)]
    [InlineData(95, 95)]
    [InlineData(100, 100)]
    [InlineData(155, 155)]
    [InlineData(250, 200)]
    public void ChangingSpeedPreservesTheFrameAndScalesElapsedTime(int requested, int expected)
    {
        const double now = 432123.45;
        var original = new LightSpeed(175);
        var changed = original.ChangeTo(requested, now);
        Assert.Equal(expected, changed.Percent);
        Assert.Equal(original.At(now), changed.At(now), 8);
        Assert.Equal(2.5 * expected / 100, changed.At(now + 2.5) - changed.At(now), 8);
        var reset = changed.ChangeTo(100, now + 2.5);
        Assert.Equal(changed.At(now + 2.5), reset.At(now + 2.5), 8);
        Assert.Equal(1, reset.At(now + 3.5) - reset.At(now + 2.5), 8);
    }

    [Fact]
    public void PreviousSavedLightsHaveNormalSpeed()
    {
        const string json = """{"LightZones":{"keyboard":{"Hex":"#A055FF","Brightness":80,"Effect":5}}}""";
        var settings = JsonSerializer.Deserialize<AppSettings>(json)!;
        Assert.Empty(settings.LightSpeeds);
        Assert.Equal(100, settings.LightZones["keyboard"].Speed.Percent);
        Assert.Equal(17.25, settings.LightZones["keyboard"].Speed.At(17.25));
    }

    [Fact]
    public void SpeedsSurviveRestartIndependentlyOfOtherModesAndDevices()
    {
        var modes = LightOption.All.Where(o => LightingPattern.IsAnimated(o.Mode)).Select(o => o.Mode).ToList();
        Assert.Equal(12, modes.Count);
        var settings = new AppSettings();
        for (int i = 0; i < modes.Count; i++)
            settings.LightSpeeds[modes[i]] = default(LightSpeed).ChangeTo(25 + i * 15, 7500);
        settings.LightZones["keyboard"] = new LightState("#A055FF", 80, RgbEffectMode.Ocean) { Speed = new LightSpeed(135) };
        settings.LightZones["mouse"] = settings.LightZones["keyboard"] with { Speed = new LightSpeed(55) };
        var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        for (int i = 0; i < modes.Count; i++)
        {
            Assert.Equal(25 + i * 15, restored.LightSpeeds[modes[i]].Percent);
            Assert.Equal(0, restored.LightSpeeds[modes[i]].At(0));
        }
        Assert.Equal(135, restored.LightZones["keyboard"].Speed.Percent);
        Assert.Equal(55, restored.LightZones["mouse"].Speed.Percent);
        Assert.Equal(135, (restored.LightZones["keyboard"] with { Brightness = 20 }).Speed.Percent);
    }
}
