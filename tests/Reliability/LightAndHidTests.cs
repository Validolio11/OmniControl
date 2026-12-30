using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using OmniControl.Core.Plugins;
using OmniControl.Core.Services;
using OmniControl.Plugins.Rgb;
using Xunit;

namespace OmniControl.Tests.Reliability;

/// <summary>Light without a single real lamp: the mathematics, the page, and devices that go silent.</summary>
public class LightAndHidTests
{
    private static readonly string[] Palettes = { "#FF0000", "#FF0000 #0000FF", "#FF0000 #00FF00 #0000FF", LightPalette.Rainbow, "", "   ", "not a colour", "#12 #GGGGGG", string.Join(' ', Enumerable.Repeat("#123456", 40)) };

    [Fact]
    public void Brush_EveryModePaletteAndExtremeStaysWithinTheColours()
    {
        double[] places = { 0, -165, 165, 0.001, -1e6, 1e6 }, moments = { 0, -5, 1.37, 1e9 };
        foreach (var mode in Enum.GetValues<RgbEffectMode>())
        foreach (var palette in Palettes)
        foreach (int size in new[] { int.MinValue, 0, 1, 20, int.MaxValue })
        foreach (int percent in new[] { -10, 0, 100, 5000 })
        foreach (var way in new[] { LightDirection.Right, LightDirection.Up, LightDirection.Out, LightDirection.In, (LightDirection)77 })
        {
            var state = new LightState("#8E00FF", percent, mode) { Look = new LightLook { Palette = palette, Size = size, Sharpness = percent, Background = percent, Direction = way } };
            foreach (double area in new[] { 0.0, 110 })
            {
                var brush = new LightBrush(state, area);
                foreach (double t in moments) foreach (double x in places)
                {
                    var c = brush.At(t, x, -x / 3);
                    if (percent <= 0) Assert.Equal(default, c);
                }
            }
        }
    }

    public static TheoryData<RgbEffectMode> Modes { get { var all = new TheoryData<RgbEffectMode>(); foreach (var m in Enum.GetValues<RgbEffectMode>()) all.Add(m); return all; } }

    /// <summary>A device gets one report for all lamps when the light says it is uniform, so then it has to be.</summary>
    [Theory, MemberData(nameof(Modes))]
    public void Brush_WhatIsCalledUniformHasOneColour(RgbEffectMode mode)
    {
        var brush = new LightBrush(new LightState("#8E00FF", 100, mode) { Look = LightLook.For(mode) with { Size = 0 } });
        if (!brush.IsUniform) return;
        for (double t = 0; t < 5; t += 0.37) Assert.Equal(brush.At(t, 0, 0), brush.At(t, 120, -30));
    }

    [Fact]
    public void Brush_UnknownModeFromAnotherVersionDoesNotFail()
        => Assert.Equal(brushOf(3), brushOf(3));
    private static RgbColor brushOf(double t) => new LightBrush(new LightState("#FF0000", 100, (RgbEffectMode)250)).At(t, 10, 10);

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void Gradient_ThreeColoursAndLessCoverTheKeyboardInTheirOrder(int count)
    {
        string[] colours = { "#FF0000", "#00FF00", "#0000FF" };
        var brush = new LightBrush(new LightState("#FFFFFF", 100, RgbEffectMode.Static) { Look = new() { Palette = string.Join(' ', colours.Take(count)), Size = 10, Sharpness = 100 } });
        var seen = new List<string>();
        for (double x = -(count * 50 - 5); x <= count * 50 - 5; x += 5) { string hex = brush.At(0, x, 0).Hex; if (colours.Contains(hex) && seen.LastOrDefault() != hex) seen.Add(hex); }
        Assert.Equal(colours.Take(count), seen);
    }

    [Theory]
    [InlineData(2)] [InlineData(7)] [InlineData(8)] [InlineData(9)] [InlineData(82)] [InlineData(255)] [InlineData(256)]
    public void Frame_AddressesEachLampOnceAndNoneOutside(int lamps)
    {
        int next = 0;
        var keyboard = KeyboardLamps.Read(lamps, 305790, 110190, data =>
        {
            int id = next++;
            data[0] = 3; BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(1), (ushort)id);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(3), (uint)(305790L * id / (lamps - 1))); BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(7), (uint)(id % 5 * 27547));
            data.AsSpan(23, 4).Fill(255); data[27] = 1;
        })!;
        var brush = new LightBrush(new LightState("#FF0000", 100, RgbEffectMode.ColorCycle));
        var ids = keyboard.Render(brush, 2).SelectMany(r => Enumerable.Range(0, r[1]).Select(slot => (int)BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(3 + slot * 2)))).ToArray();
        Assert.Equal(Enumerable.Range(0, lamps), ids);
        Assert.All(keyboard.Places, p => Assert.True(Math.Abs(p.X) <= 153 && Math.Abs(p.Y) <= 56));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(257)] [InlineData(-3)] [InlineData(65535)]
    public void Frame_AnImpossibleNumberOfLampsIsRefused(int lamps) => Assert.Null(KeyboardLamps.Read(lamps, 305790, 110190, _ => { }));

    // ===== The page =====

    private static (LightDraft Draft, AppSettings Settings) Page(RgbEffectMode effect = RgbEffectMode.ColorCycle)
    {
        var settings = new AppSettings { LastRgbHex = "#000FFF", LastRgbEffect = effect, LastRgbBrightness = 70 };
        return (new LightDraft(() => settings), settings);
    }
    private static string Kept(AppSettings s) => System.Text.Json.JsonSerializer.Serialize(new { s.LastRgbHex, s.LastRgbEffect, s.LastRgbBrightness, s.LightLooks, s.LightSpeeds });

    [Fact]
    public void Page_NothingIsKeptWithoutApply()
    {
        var (draft, settings) = Page();
        string before = Kept(settings);
        draft.PickPalette.Execute(LightPalette.Fire); draft.Size = 12; draft.Sharpness = 90; draft.Pace = 175; draft.Brightness = 5; draft.PickWay.Execute(LightDirection.In);
        draft.Effect = RgbEffectMode.Ocean; draft.Background = 80; draft.Reset.Execute(null);
        Assert.Equal(before, Kept(settings));
    }

    [Theory]
    [InlineData(RgbEffectMode.ColorCycle)] [InlineData(RgbEffectMode.Sweep)] [InlineData(RgbEffectMode.Ocean)] [InlineData(RgbEffectMode.Static)]
    public void Page_AsItWasUndoesEveryChangeOfTheEffect(RgbEffectMode effect)
    {
        var (draft, settings) = Page(effect);
        var usual = draft.State;
        draft.AddColour.Execute(null); draft.PickPalette.Execute(LightPalette.Fire); draft.Size = 17; draft.Sharpness = 3; draft.Background = 77; draft.Pace = 60; draft.PickWay.Execute(LightDirection.Up);
        draft.Save();
        draft.Reset.Execute(null);
        Assert.Equal((usual.Hex, usual.Effect, usual.Look, 100), (draft.State.Hex, draft.State.Effect, draft.State.Look, draft.Speed.Percent));
        draft.Save();
        Assert.Empty(settings.LightLooks);
        Assert.All(settings.LightSpeeds.Values, s => Assert.Equal(100, s.Percent));
    }

    [Fact]
    public void Page_EachEffectRemembersItsOwnDraft()
    {
        var (draft, _) = Page();
        draft.Size = 13;
        draft.Effect = RgbEffectMode.Ripple; draft.Size = 3;
        draft.Effect = RgbEffectMode.ColorCycle;
        Assert.Equal(13, draft.Size);
        draft.Effect = RgbEffectMode.Ripple;
        Assert.Equal(3, draft.Size);
    }

    private sealed class Lights(params string[] zones) : ILightingPlugin
    {
        public List<(string Zone, LightState State)> Applied { get; } = new();
        public HashSet<string> Silent { get; } = new();
        public Task<IReadOnlyList<RgbZoneInfo>> GetZonesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<RgbZoneInfo>>(zones.Select(z => new RgbZoneInfo { Id = z, Name = z, SupportsSoftwareEffects = true }).ToList());
        public Task<bool> ApplyZoneAsync(string zoneId, RgbColor color, int brightnessPercent, RgbEffectMode mode, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ApplyZoneAsync(string zoneId, LightState state, CancellationToken cancellationToken = default) { lock (Applied) Applied.Add((zoneId, state)); return Task.FromResult(!Silent.Contains(zoneId)); }
        public string Id => "fake.lights"; public string Name => ""; public string Description => ""; public string Version => ""; public string StatusMessage => "";
        public bool RequiresElevation => false; public bool IsSupported => true; public bool IsEnabled { get; set; } = true;
        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }

    /// <summary>Marked and lit are two different switches: the mark says who takes the next light, the power button who shines.</summary>
    [Theory]
    [InlineData(true, true)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(false, false)]
    public async Task Page_AMarkedDeviceThatIsSwitchedOffKeepsTheLightButStaysDark(bool isMarked, bool isLit)
    {
        var settings = new SettingsService();
        if (!isLit) settings.Current.DarkZones.Add("keyboard");
        using var manager = new PluginManager(settings);
        var lights = new Lights("keyboard", "mouse");
        manager.Register(lights);
        var vm = Sandbox.Window(("_settingsService", settings), ("_pluginManager", manager));
        await vm.RefreshRgbZonesAsync();
        vm.RgbZones.Single(z => z.Id == "keyboard").IsOn = isMarked;
        vm.Light.Effect = RgbEffectMode.Ocean;
        await vm.SyncAllRgbAsync();
        var sent = lights.Applied.Where(a => a.Zone == "keyboard").ToList();
        Assert.Equal(isMarked ? 1 : 0, sent.Count);
        if (isMarked) Assert.Equal(isLit ? RgbEffectMode.Ocean : RgbEffectMode.Off, sent[0].State.Effect);
        Assert.Equal(isMarked, settings.Current.LightZones.TryGetValue("keyboard", out var kept) && kept.Effect == RgbEffectMode.Ocean);
        Assert.Equal(RgbEffectMode.Ocean, settings.Current.LightZones["mouse"].Effect);
        Assert.Equal(isMarked, vm.RgbZones.Single(z => z.Id == "keyboard").IsOn);
    }

    [Fact]
    public async Task Page_ASilentDeviceIsNamedAndNotRememberedAsChanged()
    {
        var settings = new SettingsService();
        using var manager = new PluginManager(settings);
        var lights = new Lights("keyboard", "mouse") { Silent = { "mouse" } };
        manager.Register(lights);
        var vm = Sandbox.Window(("_settingsService", settings), ("_pluginManager", manager));
        await vm.RefreshRgbZonesAsync();
        await vm.SyncAllRgbAsync();
        Assert.Contains("mouse", vm.StatusToast);
        Assert.Equal(new[] { "keyboard" }, settings.Current.LightZones.Keys);
    }

    // ===== Devices that go away =====

    [Theory]
    [InlineData(typeof(IOException))] [InlineData(typeof(TimeoutException))] [InlineData(typeof(ObjectDisposedException))] [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(System.ComponentModel.Win32Exception))]
    public async Task Clock_ADeviceThatFailsLeavesTheOthersPlaying(Type error)
    {
        var clock = new LampFrameClock(10);
        int mouse = 0, keyboard = 0;
        using var good = clock.Join(_ => Interlocked.Increment(ref keyboard), () => { }, keyboard: true);
        using var bad = clock.Join(_ => { if (++mouse == 3) throw (Exception)(error == typeof(ObjectDisposedException) ? new ObjectDisposedException("x") : Activator.CreateInstance(error)!); }, () => { }, keyboard: false);
        await Task.Delay(150);
        int then = Volatile.Read(ref keyboard);
        await Task.Delay(250);
        Assert.Equal(3, mouse);
        Assert.True(Volatile.Read(ref keyboard) > then, $"{error.Name} from one device stops the light of all the others");
    }

    [Fact]
    public async Task Clock_ADeviceThatHangsDoesNotHoldTheOneWhoSwitchesTheLightOff()
    {
        // "Off", closing the window and switching a module off all end an animation from the thread of the window.
        var clock = new LampFrameClock(10);
        using var stuck = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        var light = clock.Join(_ => { entered.Set(); stuck.Wait(3000); }, () => { }, keyboard: true);
        Assert.True(entered.Wait(2000));
        var watch = Stopwatch.StartNew();
        var off = Task.Run(light.Dispose);
        bool isQuick = await Task.WhenAny(off, Task.Delay(1000)) == off;
        stuck.Set();
        await off;
        Assert.True(isQuick, $"a write that hangs holds the caller for {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Clock_NeverSendsFasterThanItWasTold()
    {
        var clock = new LampFrameClock(66);
        var at = new List<long>();
        using (clock.Join(_ => at.Add(Stopwatch.GetTimestamp()), () => { }, keyboard: true)) await Task.Delay(1100);
        Assert.InRange(at.Count, 5, 17);
        Assert.All(at.Zip(at.Skip(1)), p => Assert.True(Stopwatch.GetElapsedTime(p.First, p.Second).TotalMilliseconds >= 60));
    }

    [Fact]
    public async Task Clock_PlaysAgainAfterEveryoneHasLeft()
    {
        var clock = new LampFrameClock(10);
        for (int i = 0; i < 20; i++)
        {
            using var light = clock.Join(_ => { }, () => { }, keyboard: true);
            Assert.True(await light.FirstFrame.WaitAsync(TimeSpan.FromSeconds(2)));
        }
    }
}
