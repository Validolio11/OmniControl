using System.Text.Json;
using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using OmniControl.Plugins.Rgb;
using Xunit;

namespace OmniControl.Tests;

public class LightingPatternTests
{
    private static readonly RgbEffectMode[] Effects = Enum.GetValues<RgbEffectMode>().Where(LightingPattern.IsSoftware).ToArray();

    [Fact]
    public void PickerKeepsPreviousSettingsAndOffersTenNewEffects()
    {
        Assert.Equal(new[] { RgbEffectMode.Static, RgbEffectMode.Breathing, RgbEffectMode.ColorCycle, RgbEffectMode.Wave, RgbEffectMode.Off },
            Enumerable.Range(0, 5).Select(i => (RgbEffectMode)i));
        Assert.Equal(RgbEffectMode.ColorCycle, LightOption.For(RgbEffectMode.Wave).Mode);
        Assert.Equal(14, LightOption.All.Select(o => o.Mode).Distinct().Count());
        Assert.Equal(10, Effects.Length);
        var basic = new LightZone(new RgbZoneInfo(), true, null, true);
        var zoned = new LightZone(new RgbZoneInfo { SupportsSoftwareEffects = true }, true, null, true);
        Assert.True(basic.Supports(RgbEffectMode.Off));
        foreach (var mode in Effects)
        {
            Assert.Equal(mode, LightOption.For(mode).Mode);
            var state = new LightState("#9005FF", 65, mode);
            Assert.Equal(state, JsonSerializer.Deserialize<LightState>(JsonSerializer.Serialize(state)));
            Assert.False(basic.Supports(mode));
            Assert.True(zoned.Supports(mode));
        }
    }

    private const double Middle = 110;

    [Fact]
    public void EveryEffectMovesEverywhereAndRespectsBrightness()
    {
        var samples = new HashSet<string>();
        foreach (var mode in Enum.GetValues<RgbEffectMode>().Where(LightingPattern.IsAnimated).Where(m => m != RgbEffectMode.Wave))
        foreach (double area in new[] { 0, Middle })
        {
            var brush = new LightBrush(new LightState("#9005FF", 100, mode), area);
            var half = new LightBrush(new LightState("#9005FF", 50, mode), area);
            var frames = Enumerable.Range(0, 80).Select(i => brush.At(i * 0.17, 0, 0)).ToArray();
            Assert.True(frames.Distinct().Count() > 4, mode.ToString());
            if (area == 0) Assert.True(samples.Add(string.Join(",", Enumerable.Range(0, 80).Select(i => brush.At(i * 0.17, 60, 0).Hex + brush.At(i * 0.17, -60, 0).Hex))), mode.ToString());
            for (int i = 0; i < frames.Length; i++)
            {
                var c = half.At(i * 0.17, 37, -12);
                Assert.True(c.R <= 128 && c.G <= 128 && c.B <= 128);
            }
            Assert.Equal(default, new LightBrush(new LightState("#9005FF", 0, mode), area).At(3, 0, 0));
        }
    }

    [Fact]
    public void BandHasTheChosenWidthInCentimetresOnAnyKeyboard()
    {
        // Two hard colours at rest: each one is exactly as wide as asked.
        foreach (int size in new[] { 3, 6, 12 })
        {
            var brush = new LightBrush(new LightState("#000000", 100, RgbEffectMode.Static) { Look = new() { Palette = "#FF0000 #0000FF", Size = size, Sharpness = 100 } });
            var row = Enumerable.Range(-200, 400).Select(x => brush.At(0, x, 0).R > 127).ToArray();
            var edges = Enumerable.Range(1, row.Length - 1).Where(i => row[i] != row[i - 1]).ToArray();
            Assert.All(edges.Zip(edges.Skip(1)), e => Assert.InRange(e.Second - e.First, size * 10 - 1, size * 10 + 1));
        }
        // Zero lights the whole keyboard alike.
        var whole = new LightBrush(new LightState("#000000", 100, RgbEffectMode.ColorCycle) { Look = LightLook.For(RgbEffectMode.ColorCycle) with { Size = 0 } });
        Assert.True(whole.IsUniform);
        Assert.Equal(whole.At(5, -150, 0), whole.At(5, 150, 40));
    }

    [Fact]
    public void BothKeyboardsShowTheSameColourInTheMiddleAtTheSameMoment()
    {
        foreach (var mode in new[] { RgbEffectMode.ColorCycle, RgbEffectMode.Duet, RgbEffectMode.Sunset })
        {
            // Hard edges are softened on a coarse keyboard, so the comparison is made without them.
            var state = new LightState("#234AFF", 80, mode) { Look = LightLook.For(mode) with { Sharpness = 0 } };
            for (int i = 0; i < 40; i++)
                Assert.Equal(new LightBrush(state).At(i * 0.31, 0, 0), new LightBrush(state, Middle).At(i * 0.31, 0, 0));
        }
    }

    [Theory]
    [InlineData(LightDirection.Right, 1)]
    [InlineData(LightDirection.Left, -1)]
    public void WaveRunsTheChosenWayEvenOnThreeAreas(LightDirection way, int step)
    {
        var look = LightLook.For(RgbEffectMode.Sweep) with { Direction = way, Size = 2 };
        var brush = new LightBrush(new LightState("#FF0000", 100, RgbEffectMode.Sweep) { Look = look }, Middle);
        var peaks = Enumerable.Range(0, 60).Select(i => Enumerable.Range(0, 3).MaxBy(zone => brush.At(i * 0.05, (zone - 1) * Middle, 0).R)).ToArray();
        var moves = peaks.Zip(peaks.Skip(1)).Where(p => p.First != p.Second).Select(p => (p.Second - p.First + 3) % 3).ToArray();
        Assert.NotEmpty(moves);
        Assert.All(moves, m => Assert.Equal((step + 3) % 3, m));
    }

    [Fact]
    public void RingsAreSymmetricAndUpAndDownFollowTheRows()
    {
        var ring = new LightBrush(new LightState("#FF0000", 100, RgbEffectMode.Ripple));
        var up = new LightBrush(new LightState("#FF0000", 100, RgbEffectMode.Sweep) { Look = LightLook.For(RgbEffectMode.Sweep) with { Direction = LightDirection.Up } });
        for (int i = 0; i < 20; i++)
        {
            Assert.Equal(ring.At(i * 0.2, -80, 20), ring.At(i * 0.2, 80, -20));
            Assert.Equal(up.At(i * 0.2, -80, 20), up.At(i * 0.2, 80, 20));
        }
        Assert.Contains(Enumerable.Range(0, 20), i => up.At(i * 0.2, 0, -45) != up.At(i * 0.2, 0, 45));
    }

    [Fact]
    public void RainbowIsVividAndHasNoDarkPlaces()
    {
        var brush = new LightBrush(new LightState("#000000", 100, RgbEffectMode.ColorCycle));
        var colours = Enumerable.Range(0, 400).Select(i => brush.At(i * 0.03, 0, 0)).ToList();
        Assert.All(colours, c => Assert.True(Math.Max(c.R, Math.Max(c.G, c.B)) >= 195));
        Assert.True(colours.Count(c => Math.Min(c.R, Math.Min(c.G, c.B)) <= 60) > 380);
    }

    [Fact]
    public void BackgroundAndSharpnessDoWhatTheySay()
    {
        LightState Sweep(int background, int sharpness) => new("#FF0000", 100, RgbEffectMode.Sweep) { Look = LightLook.For(RgbEffectMode.Sweep) with { Background = background, Sharpness = sharpness } };
        byte[] Row(LightState s) { var b = new LightBrush(s); return Enumerable.Range(-150, 300).Select(x => b.At(1, x, 0).R).ToArray(); }
        Assert.Equal(0, Row(Sweep(0, 60)).Min());
        Assert.InRange(Row(Sweep(40, 60)).Min(), 100, 104);
        int Between(int sharpness) => Row(Sweep(0, sharpness)).Count(r => r is > 12 and < 243);
        Assert.True(Between(0) > 3 * Between(90));
    }

    [Theory]
    [InlineData("#FF1414", "#FF0101")]
    [InlineData("#FF0000", "#FF0000")]
    [InlineData("#FFFFFF", "#FFFFFF")]
    [InlineData("#808080", "#808080")]
    [InlineData("#000000", "#000000")]
    public void LampsGetPureColoursAtTheSameStrength(string screen, string lamp)
        => Assert.Equal(lamp, RgbColor.FromHex(screen).ForLamps().Hex);

    [Fact]
    public void ReadySetsAreAtFullStrength()
        => Assert.All(LightPalette.All.Where(p => p.Colours is not (LightPalette.Fire or "#00961E #14FF28 #C8FF1E")).SelectMany(p => LightLook.Split(p.Colours, "#000000")),
            c => Assert.Equal(255, Math.Max(c.R, Math.Max(c.G, c.B))));
}
