using System.IO;
using OmniControl.Core.Models;
using OmniControl.Plugins.Gigabyte;
using Xunit;

namespace OmniControl.Tests;

public class LaptopLightTests
{
    private static readonly RgbColor Red = new(255, 0, 0), Green = new(0, 255, 0), Blue = new(0, 0, 255), Black = new(0, 0, 0);

    private sealed class FakeTime : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Pass(TimeSpan by) => _ticks += by.Ticks;
    }

    /// <summary>Answers like the controllers of an AORUS 16X: keeps the last command for each area.</summary>
    private sealed class FakePipe(FakeTime time, bool isBack = false) : ILightPipe
    {
        private readonly Dictionary<byte, byte[]> _kept = new();
        private byte _asked;
        private byte[] _last = Array.Empty<byte>();
        public List<(byte[] Report, long At)> Commands { get; } = new();
        private int _writes;
        public int Writes => Volatile.Read(ref _writes);
        public IEnumerable<string> Changes => Commands.Where(c => c.Report[1] < 0x80).Select(c => Convert.ToHexString(c.Report, 1, 6));
        public bool IsHung { get; set; }
        public byte Patch { get; set; } = 0x0F;
        private bool _isVersion;

        public void Write(byte[] report)
        {
            Commands.Add((report, time.GetTimestamp()));
            if (report[1] == 8) Interlocked.Increment(ref _writes);
            if (IsHung) throw new IOException("SetFeature failed.");
            _isVersion = report[1] == 0x80;
            if (report[1] is 0x88 or 0x80) _asked = report[2];
            else _kept[report[2]] = _last = report;
            // Recorded on an AORUS 16X: once an area has a colour, the effect reads as 9.
            if (!isBack && report[1] == 8 && report[2] >= 3 && _kept.TryGetValue(2, out var effect)) _kept[2] = effect.Select((b, i) => i == 3 ? (byte)9 : b).ToArray();
        }

        public byte[] Read()
        {
            if (_isVersion) return new byte[] { 0, 0x80, 10, Patch, 0, 0, 0, 0, 0 };
            // The back answers every question with its last command.
            if (isBack) return _kept.Count == 0 ? new byte[9] : new byte[] { 0, 0x88 }.Concat(_last[2..8]).Append((byte)0).ToArray();
            if (!_kept.TryGetValue(_asked, out var kept)) return new byte[9];
            // Areas answer with their colour from the third byte, effects leave the area out.
            return new byte[] { 0, 0x88, 0, kept[3], kept[4], kept[5], kept[6], kept[7], 0 };
        }

        public void Dispose() { }
    }

    private readonly FakeTime _time = new();
    private readonly FakePipe _keyboardPipe, _backPipe;
    private readonly LaptopLights _lights;

    public LaptopLightTests()
    {
        (_keyboardPipe, _backPipe) = (new FakePipe(_time), new FakePipe(_time, isBack: true));
        _lights = new LaptopLights(new ZonedKeyboard(Controller(_keyboardPipe)), new BackLight(Controller(_backPipe)));
    }

    private LightController Controller(ILightPipe pipe) => new(() => pipe, _time, _time.Pass);

    [Fact]
    public void Controller_NeverSendsFasterThanGigabyte()
    {
        for (int i = 0; i < 5; i++) Assert.True(_lights.ApplyBack(i % 2 == 0 ? Red : Blue, 100, RgbEffectMode.Static));
        var at = _backPipe.Commands.Select(c => c.At).ToList();
        Assert.Equal(11, at.Count); // five colours, five answers and the version once
        Assert.All(at.Zip(at.Skip(1)), pair => Assert.True(pair.Second - pair.First >= LightController.Pace.Ticks));
    }

    [Fact]
    public void Controller_LeavesASilentDeviceAlone()
    {
        _backPipe.IsHung = true;
        for (int i = 0; i < 20; i++) Assert.False(_lights.ApplyBack(Red, 100, RgbEffectMode.Static));
        Assert.Equal(LightController.Patience, _backPipe.Commands.Count);
        _backPipe.IsHung = false;
        Assert.False(_lights.ApplyBack(Red, 100, RgbEffectMode.Static));
        _time.Pass(LightController.Rest);
        Assert.True(_lights.ApplyBack(Red, 100, RgbEffectMode.Static));
    }

    [Fact]
    public void Controller_OpensAgainAfterSleep()
    {
        FakePipe old = new(_time), fresh = new(_time);
        var pipes = new Queue<ILightPipe>(new[] { old, fresh });
        using var controller = new LightController(pipes.Dequeue, _time, _time.Pass);
        Assert.True(controller.Send(LightProtocol.Question(0)));
        old.IsHung = true;
        Assert.True(controller.Send(LightProtocol.Question(0)));
        Assert.Single(fresh.Commands);
    }

    [Fact]
    public void Back_TakesAnyColourAndOneRainbowForAllParts()
    {
        Assert.True(_lights.ApplyBack(new RgbColor(200, 100, 50), 50, RgbEffectMode.Static));
        Assert.True(_lights.ApplyBack(Green, 100, RgbEffectMode.ColorCycle));
        Assert.True(_lights.ApplyBack(Green, 0, RgbEffectMode.Static));
        // The second one was seen to move both strips and the logo of an AORUS 16X as one.
        Assert.Equal(new[] { "080109643219", "080004023208", "080001050002" }, _backPipe.Changes);
    }

    [Fact]
    public void Back_WithOlderFirmwareGetsTheNearestOfSevenColours()
    {
        _backPipe.Patch = 0x0E; // there an exact colour reached the left strip alone
        Assert.True(_lights.ApplyBack(new RgbColor(20, 200, 40), 100, RgbEffectMode.Static));
        Assert.Equal(new[] { "080001053202" }, _backPipe.Changes);
        Assert.Equal((14, 15), (LightProtocol.Version(Convert.FromHexString("00800A0E0000000000")), LightProtocol.Version(Convert.FromHexString("00800A0F0000000000"))));
    }

    [Fact]
    public void Back_KeepsItsLightWhenTheKeyboardChanges()
    {
        Assert.True(_lights.ApplyBack(Blue, 100, RgbEffectMode.Static));
        Assert.True(_lights.ApplyKeyboard(Red, 100, RgbEffectMode.Static));
        Assert.Equal(new[] { "0801090000FF", "0801090000FF" }, _backPipe.Changes);
        Assert.True(_backPipe.Commands[^2].At > _keyboardPipe.Commands[^1].At);
    }

    [Fact]
    public void Keyboard_GoesOnAndOffWithoutAnEffectInBetween()
    {
        Assert.True(_lights.ApplyBack(Blue, 100, RgbEffectMode.Static));
        Assert.True(_lights.ApplyKeyboard(Red, 100, RgbEffectMode.Static));
        int before = _keyboardPipe.Changes.Count(), back = _backPipe.Commands.Count;
        Assert.True(_lights.ApplyKeyboard(Black, 0, RgbEffectMode.Off));
        Assert.True(_lights.ApplyKeyboard(Black, 0, RgbEffectMode.Off));
        Assert.True(_lights.ApplyKeyboard(Red, 40, RgbEffectMode.Static));
        // Seen on an AORUS 16X: an effect before the black areas made the keyboard blink three times.
        Assert.Equal(new[]
        {
            "080300000032", "080400000032", "080500000032",
            "080300000032", "080400000032", "080500000032",
            "080366000032", "080466000032", "080566000032"
        }, _keyboardPipe.Changes.Skip(before));
        Assert.Equal(back, _backPipe.Commands.Count);
    }

    [Theory]
    [InlineData(40, "66")]
    [InlineData(0, "00")]
    public void Keyboard_ThatHasToBePreparedDoesNotFlashAtFullBrightness(int percent, string red)
    {
        Assert.True(_lights.ApplyKeyboard(Red, percent, RgbEffectMode.Static));
        Assert.Equal("080201053201", _keyboardPipe.Changes.First()); // red, not the white that black would be taken for
        Assert.All(_keyboardPipe.Changes.Skip(1), c => Assert.Equal(red + "000032", c[4..]));
    }

    [Fact]
    public void Keyboard_GivesTheBackItsLightAgainAfterAnEffect()
    {
        using var lights = _lights;
        Assert.True(_lights.ApplyBack(Blue, 100, RgbEffectMode.Static));
        Assert.True(_lights.ApplyKeyboard(Red, 100, RgbEffectMode.Breathing));
        Assert.Equal(2, _backPipe.Changes.Count());
    }

    [Fact]
    public void LiveKeyboard_DoesNotFlashWhenItIsReady()
    {
        // Recorded on an AORUS 16X: the reply while the areas show colours of their own.
        Assert.True(LightProtocol.IsReadyForColours(Convert.FromHexString("008800090532070100"), LightProtocol.MaxLevel));
        Assert.False(LightProtocol.IsReadyForColours(Convert.FromHexString("008800030532080100"), LightProtocol.MaxLevel));
        Assert.False(LightProtocol.IsReadyForColours(Convert.FromHexString("008800090519070100"), LightProtocol.MaxLevel));
    }

    [Fact]
    public void KeyboardRainbow_IsDrawnByTheProgramAndStops()
    {
        // Real time here: the rainbow runs on its own thread.
        var pipe = new FakePipe(new FakeTime());
        using var lights = new LaptopLights(new ZonedKeyboard(new LightController(() => pipe)), null);
        Assert.True(lights.ApplyKeyboard(Red, 100, RgbEffectMode.ColorCycle));
        Thread.Sleep(900);
        int first = pipe.Commands.Count;
        // The same wish again is not seen.
        Assert.True(lights.ApplyKeyboard(Red, 100, RgbEffectMode.ColorCycle));
        Assert.True(lights.ApplyKeyboard(Green, 100, RgbEffectMode.Static));
        int stopped = pipe.Commands.Count;
        Thread.Sleep(300);
        Assert.Equal(stopped, pipe.Commands.Count);
        Assert.True(first > 10);
        Assert.DoesNotContain(pipe.Changes, c => c.StartsWith("080203")); // never the rainbow of the controller
        Assert.Single(pipe.Changes, c => c.StartsWith("0802"));            // one effect, at the start
    }

    [Theory]
    [InlineData(100)]
    [InlineData(150)]
    public void PulseUsesZonedColoursWithoutChangingFirmwareSpeed(int speed)
    {
        using var lights = _lights;
        Assert.True(lights.ApplyKeyboard(Blue, 100, RgbEffectMode.Static));
        int writes = _keyboardPipe.Writes;
        Assert.True(lights.ApplyKeyboard(Blue, 100, RgbEffectMode.Breathing, new LightSpeed(speed)));
        Assert.True(SpinWait.SpinUntil(() => _keyboardPipe.Writes >= writes + 3, 2000));
        Assert.True(lights.ApplyKeyboard(Black, 0, RgbEffectMode.Off));
        Assert.DoesNotContain(_keyboardPipe.Changes.Skip(writes), c => c.StartsWith("0802"));
        Assert.Empty(_backPipe.Commands);
        var times = _keyboardPipe.Commands.Select(c => c.At).ToList();
        Assert.All(times.Zip(times.Skip(1)), pair => Assert.True(pair.Second - pair.First >= LightController.Pace.Ticks));
    }

    [Fact]
    public void SoftwareEffects_LeaveOlderKeyboardsAndBackAlone()
    {
        using var older = new LaptopLights(new OlderLight(Controller(_keyboardPipe)), new BackLight(Controller(_backPipe)));
        Assert.False(older.HasZonedKeyboard);
        foreach (var mode in Enum.GetValues<RgbEffectMode>().Where(LightingPattern.IsSoftware))
        {
            Assert.False(older.ApplyKeyboard(Red, 100, mode));
            Assert.False(older.ApplyBack(Red, 100, mode));
        }
        Assert.Empty(_keyboardPipe.Commands);
        Assert.Empty(_backPipe.Commands);
    }

    [Fact]
    public void SoftwareEffects_ReuseReadyZonesAndStopOnOff()
    {
        using var lights = _lights;
        Assert.True(lights.HasZonedKeyboard);
        Assert.True(lights.ApplyKeyboard(Red, 100, RgbEffectMode.Static));
        var before = _keyboardPipe.Changes.Count();
        Assert.True(lights.ApplyKeyboard(Red, 70, RgbEffectMode.Ocean));
        Assert.True(SpinWait.SpinUntil(() => _keyboardPipe.Writes >= before + 6, 2000));
        Assert.True(lights.ApplyKeyboard(Black, 0, RgbEffectMode.Off));
        var changes = _keyboardPipe.Changes.Skip(before).ToList();
        Assert.All(changes, command => Assert.Contains(command[..4], new[] { "0803", "0804", "0805" }));
        Assert.Equal(new[] { "080300000032", "080400000032", "080500000032" }, changes.TakeLast(3));
        var at = _keyboardPipe.Commands.Select(c => c.At).ToList();
        Assert.All(at.Zip(at.Skip(1)), pair => Assert.True(pair.Second - pair.First >= LightController.Pace.Ticks));
        Assert.Empty(_backPipe.Commands);
    }

    [Fact]
    public void Protocol_MatchesRecordedReports()
    {
        // Recorded on an AORUS 16X: the reply of an ignored command and of a kept one.
        var sent = LightProtocol.Effect(2, new RgbColor(255, 255, 255), 80, RgbEffectMode.Static);
        Assert.Equal(Convert.FromHexString("00080201052807"), sent[..7]);
        Assert.False(LightProtocol.IsKept(sent, new byte[9]));
        Assert.False(LightProtocol.IsKept(sent, null));
        Assert.True(LightProtocol.IsKept(sent, Convert.FromHexString("008800010528070100")));
        // The reply after an exact colour, which reaches only the left strip of the back.
        Assert.False(LightProtocol.IsKept(LightProtocol.Effect(0, Green, 100, RgbEffectMode.Static), Convert.FromHexString("00880109FF00000000")));
    }

    [Fact]
    public void Protocol_OlderModels()
    {
        // From OpenRGB, GigabyteAorusLaptopController: blue at full brightness is 08 01 00 00 FF 32 00 C5.
        Assert.Equal(Convert.FromHexString("0008010000FF3200C5"), LightProtocol.Older(Blue, 100, RgbEffectMode.Static));
        Assert.Equal(Convert.FromHexString("0008010000000000F6"), LightProtocol.Older(Green, 80, RgbEffectMode.Off));
        Assert.Equal(Convert.FromHexString("00080002052803"), LightProtocol.Older(new RgbColor(0xF9, 0xE2, 0x4A), 80, RgbEffectMode.Breathing)[..7]);
        Assert.Equal(8, LightProtocol.Older(Blue, 100, RgbEffectMode.ColorCycle)[3]);
    }

    [Theory]
    [InlineData("#FF2A2A", 1)] [InlineData("#17C964", 2)] [InlineData("#F9E24A", 3)] [InlineData("#2F6BFF", 4)]
    [InlineData("#FF6B35", 5)] [InlineData("#B04CFF", 6)] [InlineData("#FFFFFF", 7)] [InlineData("#000000", 7)] [InlineData("#FF0040", 1)]
    public void Protocol_PicksTheNearestColour(string hex, int index) => Assert.Equal(index, LightProtocol.PaletteIndex(RgbColor.FromHex(hex)));
}
