using System.Text.Json;
using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using Xunit;

namespace OmniControl.Tests;

public class LightDraftTests
{
    private readonly AppSettings _settings = new() { LastRgbHex = "#000FFF", LastRgbEffect = RgbEffectMode.ColorCycle, LastRgbBrightness = 80 };
    private LightDraft Draft() => new(() => _settings);

    [Fact]
    public void ColoursOfARainbowCanBeChangedAddedAndRemoved()
    {
        var light = Draft();
        Assert.Equal(8, light.Slots.Count);
        Assert.False(light.CanAdd);
        light.PickPalette.Execute("#FF0082 #00E6F0");
        Assert.False(light.CanRemove); // a flow needs two
        light.PickSlot.Execute(1);
        light.PickColour.Execute("#FFFFFF");
        Assert.Equal("#FF0082 #FFFFFF", light.State.Look!.Palette);
        light.AddColour.Execute(null);
        Assert.Equal(3, light.Slots.Count);
        Assert.True(light.Slots[2].IsChosen);
        light.RemoveColour.Execute(null);
        Assert.Equal("#FF0082 #FFFFFF", light.State.Look!.Palette);
        Assert.Equal("#000FFF", light.State.Hex); // the common colour of the other effects is untouched
        light.Reset.Execute(null);
        Assert.Null(light.State.Look);
    }

    [Fact]
    public void OneColourEffectsShareTheirColourUntilTheyGetASet()
    {
        var light = Draft();
        light.Effect = RgbEffectMode.Sweep;
        light.PickColour.Execute("#17C964");
        light.Effect = RgbEffectMode.Ripple;
        Assert.Equal("#17C964", light.Slots.Single().Hex);
        light.AddColour.Execute(null);
        Assert.Equal(2, light.Slots.Count);
        light.Effect = RgbEffectMode.Sweep;
        Assert.Single(light.Slots);
        light.Effect = RgbEffectMode.Ripple;
        light.RemoveColour.Execute(null);
        Assert.Null(light.State.Look);
    }

    [Fact]
    public void NothingIsKeptBeforeApplyAndEverythingAfterIt()
    {
        var light = Draft();
        light.Size = 9; light.Sharpness = 85; light.PickWay.Execute(LightDirection.In); light.Pace = 150;
        Assert.Empty(_settings.LightLooks);
        light.Save();
        var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(_settings))!;
        var again = new LightDraft(() => restored);
        Assert.Equal((9, 85, LightDirection.In, 150), (again.Size, again.Sharpness, again.Way, again.Pace));
        Assert.Equal(light.State.Look, again.State.Look);
        again.Reset.Execute(null);
        again.Save();
        Assert.Empty(restored.LightLooks);
    }

    [Fact]
    public void OnlyWhatAnEffectHasIsOffered()
    {
        var light = Draft();
        light.Effect = RgbEffectMode.Static;
        Assert.False(light.HasSize || light.HasSharpness || light.HasBackground || light.HasWay || light.HasSpeed);
        light.AddColour.Execute(null);
        Assert.True(light.HasSize && light.HasSharpness && light.HasWay);
        light.Effect = RgbEffectMode.Breathing;
        Assert.True(!light.HasSize && light.HasSharpness && light.HasBackground && !light.HasWay && light.HasSpeed);
        light.Effect = RgbEffectMode.Off;
        Assert.Empty(light.Slots);
        light.PickColour.Execute("#FF2A2A");
        Assert.Equal((RgbEffectMode.Static, "#FF2A2A"), (light.Effect, light.Slots[0].Hex));
    }

    [Fact]
    public void ControllerWithOneColourGetsTheFirstOfTheSet()
    {
        var state = new LightState("#000FFF", 70, RgbEffectMode.Static) { Look = new() { Palette = "#FF0000 #00FF00" }, Speed = new LightSpeed(150) };
        Assert.Equal(new LightState("#FF0000", 70, RgbEffectMode.Static), state.Plain());
        Assert.Equal("#000FFF", new LightState("#000FFF", 70, RgbEffectMode.Breathing).Plain().Hex);
    }
}
