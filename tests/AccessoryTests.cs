using System.Buffers.Binary;
using System.Text.Json;
using OmniControl.App.Controls;
using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using OmniControl.Plugins.Peripherals.Audio;
using OmniControl.Plugins.Rgb;
using Xunit;

namespace OmniControl.Tests;

public sealed class AccessoryTests
{
    [Fact]
    public void OldSettingsOptInToNothing_AndMappingsRoundTrip()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("""{"SelectedAudioEqPreset":"bass","LastRgbBrightness":52}""")!;
        var p = settings.Accessories;
        Assert.False(p.FlashCharge || p.IdleLights || p.NovaProfiles || p.FollowMouse);
        Assert.Equal(KeyResponse.None, p.Response);
        Assert.Empty(p.Actions);
        p.Actions[Gesture.Back] = GestureAction.Precision;
        p.Actions[Gesture.Play] = GestureAction.Microphone;
        p.BluetoothEq = "voice";
        p.UsbEq = "gaming";
        p.FlashThreshold = 40;
        p.FadeMs = 1600;
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        Assert.Equal("bass", copy.SelectedAudioEqPreset);
        Assert.Equal(52, copy.LastRgbBrightness);
        Assert.Equal(p.Actions, copy.Accessories.Actions);
        Assert.Equal(("voice","gaming",40,1600), (copy.Accessories.BluetoothEq,copy.Accessories.UsbEq,copy.Accessories.FlashThreshold,copy.Accessories.FadeMs));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(40)]
    public void WarningIsOnceAcrossSleepFluctuationsAndRestarts(int threshold)
    {
        var p = new DevicePreferences { FlashCharge = true, FlashThreshold = threshold };
        Assert.False(p.CheckBattery(threshold + 1, true));
        Assert.False(p.CheckBattery(threshold, false));
        Assert.True(p.CheckBattery(threshold, true));
        p = JsonSerializer.Deserialize<DevicePreferences>(JsonSerializer.Serialize(p))!;
        foreach (int? level in new int?[] { null, 0, threshold - 5, threshold + 4, threshold, 10, 101 })
            Assert.False(p.CheckBattery(level, true));
        Assert.False(p.CheckBattery(threshold + 5, false));
        Assert.True(p.CheckBattery(threshold - 1, true));
    }

    [Fact]
    public void PrecisionRestoresAfterLastReleaseOrDisable()
    {
        int speed = 13;
        var writes = new List<int>();
        var hold = new PrecisionHold(() => speed, v => { writes.Add(speed = v); return true; });
        Assert.True(hold.Press(Gesture.Back, 3));
        Assert.True(hold.Press(Gesture.Back, 3));
        Assert.True(hold.Press(Gesture.Forward, 3));
        hold.Release(Gesture.Back);
        Assert.Equal(3, speed);
        hold.Release(Gesture.Forward);
        Assert.Equal(13, speed);
        hold.Press(Gesture.Forward, 6);
        Assert.True(hold.Restore());
        Assert.True(hold.Restore());
        Assert.Equal(new[] { 3,13,6,13 }, writes);
        hold.Press(Gesture.Back, 18);
        hold.Release(Gesture.Back);
        Assert.Equal(4, writes.Count);
        Assert.False(hold.Active);
    }

    [Fact]
    public void PrecisionHandlesFailuresAndDoesNotUndoAnExplicitChange()
    {
        int speed = 0;
        bool permitted = false;
        var hold = new PrecisionHold(() => speed, v => { if (permitted) speed = v; return permitted; });
        Assert.False(hold.Press(Gesture.Back, 4));
        speed = 10;
        Assert.False(hold.Press(Gesture.Back, 4));
        permitted = true;
        hold.Press(Gesture.Back, 4);
        permitted = false;
        Assert.False(hold.Release(Gesture.Back));
        Assert.True(hold.Active);
        permitted = true;
        Assert.True(hold.Restore());
        Assert.Equal(10, speed);
        hold.Press(Gesture.Back, 4);
        speed = 8;
        hold.Restore();
        Assert.Equal(8, speed);
    }

    [Fact]
    public void OnlySideButtonsCanHoldPrecision()
    {
        var p = new DevicePreferences();
        int changed = 0;
        foreach (var g in Enum.GetValues<Gesture>())
        {
            var row = new GestureRow(g, p, () => changed++);
            Assert.Equal(g is Gesture.Back or Gesture.Forward, row.Choices.Any(c => c.Id == GestureAction.Precision));
            row.Selected = row.Choices.Single(c => c.Id == GestureAction.Microphone);
            Assert.Equal(GestureAction.Microphone, p.Actions[g]);
            row.Selected = row.Choices[0];
        }
        Assert.Empty(p.Actions);
        Assert.Equal(Enum.GetValues<Gesture>().Length * 2, changed);
    }

    [Theory]
    [InlineData("Навушники (SteelSeries Arctis Nova 5X)", "BTHENUM", NovaLink.Bluetooth)]
    [InlineData("Arctis Nova 5X Hands-Free", "BTHHFENUM", NovaLink.Bluetooth)]
    [InlineData("Headset (Arctis Nova 5X)", "USB", NovaLink.Usb)]
    [InlineData("Headset (SteelSeries Arctis Nova 5)", "USB", NovaLink.Usb)]
    [InlineData("Arctis Nova 5X", "SWD", NovaLink.None)]
    [InlineData("Arctis Nova 5P", "BTHENUM", NovaLink.None)]
    [InlineData("Arctis Nova 7", "USB", NovaLink.None)]
    [InlineData("Динаміки", "HDAUDIO", NovaLink.None)]
    public void NovaIsIdentifiedByEndpointAndBus(string name, string bus, NovaLink expected)
        => Assert.Equal(expected, NovaAudio.Identify(name, bus));

    [Fact]
    public void NovaSelectionLeavesOtherOutputsAlone()
    {
        var p = new DevicePreferences { BluetoothMax = 45, UsbMax = 80 };
        Assert.Equal("voice", p.Preset(NovaLink.Usb, "voice"));
        Assert.Equal(100, p.Ceiling(NovaLink.Bluetooth));
        p.NovaProfiles = true;
        Assert.Equal(("music",45), (p.Preset(NovaLink.Bluetooth,"voice"), p.Ceiling(NovaLink.Bluetooth)));
        Assert.Equal(("fps",80), (p.Preset(NovaLink.Usb,"voice"), p.Ceiling(NovaLink.Usb)));
        Assert.Equal(("voice",100), (p.Preset(NovaLink.None,"voice"), p.Ceiling(NovaLink.None)));
    }

    private static KeyboardLamps Map()
    {
        int i = 1;
        return KeyboardLamps.Read(3, 120000, 60000, b =>
        {
            int id = i++ % 3;
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(1), (ushort)id);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(3), (uint)(10000 + id * 50000));
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(7), 30000);
            b.AsSpan(23, 4).Fill(255);
            b[27] = 1;
            b[28] = (byte)(id == 0 ? 4 : id == 1 ? 11 : 80);
        })!;
    }

    [Fact]
    public void OnlyRogPhysicalPositionsProduceKeyOrigins()
    {
        Assert.True(AccessoryInput.IsRog("HID#VID_0b05&PID_1ACE&MI_00"));
        Assert.True(AccessoryInput.IsRog("HID#VID_0B05&PID_1B06"));
        Assert.False(AccessoryInput.IsRog("HID#VID_1044&PID_1ACE"));
        var map = Map();
        Assert.True(map.TryPlace(AccessoryInput.Usage(0x1E, false), out var a));
        Assert.Equal(map.Places[0], a);
        Assert.True(map.TryPlace(AccessoryInput.Usage(0x4B, true), out var left));
        Assert.Equal(map.Places[2], left);
        Assert.False(map.TryPlace(AccessoryInput.Usage(0x4B, false), out _));
        Assert.False(map.TryPlace(0, out _));
    }

    private static RgbColor Colour(byte[][] frames, int id = 0)
    {
        var report = frames[0];
        int offset = report[0] == 5 ? 6 : 19 + 4 * id;
        return new(report[offset], report[offset + 1], report[offset + 2]);
    }

    [Fact]
    public void GlowOnOneKeyAndMouseReturnsToSteadyBaselineOnlyOnce()
    {
        var map = Map();
        var fx = new RogFeedback();
        fx.Configure(new() { Response = KeyResponse.Glow, FadeMs = 900, FollowMouse = true });
        var state = new LightState("#123456", 100, RgbEffectMode.Static);
        var keys = new LampFrames(state, map, map.Center, 5, 51, 3, fx);
        var mouse = new LampFrames(state, null, map.Center, 5, 51, 1, fx, true);
        var original = Colour(keys.Render(0));
        Assert.Empty(keys.Render(0.1));
        fx.Hit(map.Places[0], 1);
        var frame = keys.Render(1.1);
        Assert.NotEqual(original, Colour(frame));
        Assert.Equal(original, Colour(frame, 1));
        Assert.Equal(Colour(frame), Colour(mouse.Render(1.1)));
        Assert.Equal(original, Colour(keys.Render(2)));
        Assert.Empty(keys.Render(2.1));
    }

    [Fact]
    public void WaveSharesOneTickForEveryAnimatedBaseEvenIfAnotherHitArrives()
    {
        var map = Map();
        var modes = Enum.GetValues<RgbEffectMode>().Where(LightingPattern.IsAnimated).ToArray();
        // The editor has 12 animated choices. Old settings can still contain Wave.
        Assert.Equal(12, LightOption.All.Count(option => LightingPattern.IsAnimated(option.Mode)));
        Assert.Contains(RgbEffectMode.Wave, modes);
        foreach (var mode in modes)
        {
            var fx = new RogFeedback();
            fx.Configure(new() { Response = KeyResponse.Wave, FadeMs = 1000, FollowMouse = true });
            var state = new LightState("#994422", 80, mode);
            var keys = new LampFrames(state, map, map.Center, 5, 51, 3, fx);
            var mouse = new LampFrames(state, null, map.Center, 5, 51, 1, fx, true);
            fx.Hit(map.Places[0], 0);
            var center = Colour(keys.Render(0.25), 1);
            fx.Hit(map.Center, 0.25);
            Assert.Equal(center, Colour(mouse.Render(0.25)));
            Assert.Equal(LightingPattern.At(state, 1.5).ForLamps(), Colour(keys.Render(1.5), 1));
            Assert.Equal(LightingPattern.At(state, 1.5).ForLamps(), Colour(mouse.Render(1.5)));
        }
    }

    [Fact]
    public void IdleAndThreeWarningFlashesPreservePhaseAndNeverWakeDarkZones()
    {
        var map = Map();
        var fx = new RogFeedback();
        fx.Configure(new() { IdleLights = true, FlashCharge = true });
        var state = new LightState("#FF0000", 60, RgbEffectMode.ColorCycle);
        var keys = new LampFrames(state, map, map.Center, 5, 51, 3, fx);
        var mouse = new LampFrames(state, null, map.Center, 5, 51, 1, fx, true);
        var off = new LampFrames(state with { Effect = RgbEffectMode.Off }, map, map.Center, 5, 51, 3, fx);
        fx.SetIdle(true);
        Assert.Equal(default, Colour(keys.Render(1)));
        Assert.Empty(keys.Render(2));
        Assert.Equal(LightingPattern.At(state, 2).ForLamps(), Colour(mouse.Render(2)));
        fx.SetIdle(false);
        Assert.Equal(LightingPattern.At(state, 3).ForLamps(), Colour(keys.Render(3), 1));
        fx.Flash(4);
        foreach (double time in new[] { 4.1, 4.7, 5.3 })
        {
            Assert.Equal(new RgbColor(153,57,0).ForLamps(), Colour(keys.Render(time)));
            Assert.Equal(default, Colour(off.Render(time)));
            Assert.Equal(LightingPattern.At(state, time).ForLamps(), Colour(mouse.Render(time)));
            Assert.Equal(default, Colour(keys.Render(time + 0.3)));
        }
        Assert.True(keys.NeedsRestore);
        Assert.Equal(LightingPattern.At(state, 6).ForLamps(), Colour(keys.Render(6), 1));
        Assert.False(keys.NeedsRestore);
    }
}
