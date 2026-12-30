using OmniControl.Plugins.HardwareGeneric;
using System.IO;
using System.Net;
using System.Text;
using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using OmniControl.Core.Plugins;
using OmniControl.Plugins.Drivers;
using OmniControl.Plugins.Gigabyte;
using OmniControl.Plugins.Peripherals;
using OmniControl.Plugins.Peripherals.Audio;
using OmniControl.Plugins.Rgb;
using Xunit;

namespace OmniControl.Tests;

public class DeviceTests
{
    private const int Rate = 48000;

    private static double[] Only(int band, double gain) => EqFilter.BandsHz.Select((_, i) => i == band ? gain : 0).ToArray();

    private static float[] Tone(double hz, double level, int frames)
    {
        var data = new float[frames * 2];
        for (int i = 0; i < frames; i++) data[i * 2] = data[i * 2 + 1] = (float)(level * Math.Sin(2 * Math.PI * hz * i / Rate));
        return data;
    }

    private static double Rms(ReadOnlySpan<float> data)
    {
        double sum = 0;
        foreach (var v in data) sum += v * v;
        return Math.Sqrt(sum / data.Length);
    }

    private static float[] Filtered(double[] gains, double hz, double level)
    {
        var filter = new EqFilter(Rate);
        filter.SetGains(gains);
        var data = Tone(hz, level, Rate);
        for (int i = 0; i < data.Length; i += 960) filter.Process(data.AsSpan(i, 960));
        return data;
    }

    [Theory]
    [InlineData(1, 6)]
    [InlineData(5, -12)]
    [InlineData(5, 12)]
    [InlineData(8, -6)]
    public void Equalizer_ChangesItsBandByTheAskedAmount(int band, double gain)
    {
        var gains = Only(band, gain);
        var output = Filtered(gains, EqFilter.BandsHz[band], 0.1);
        double change = 20 * Math.Log10(Rms(output.AsSpan(Rate)) / Rms(Tone(EqFilter.BandsHz[band], 0.1, Rate).AsSpan(Rate)));
        Assert.Equal(gain, change - 20 * Math.Log10(EqFilter.Preamp(gains, Rate)), 0.2);
    }

    [Fact]
    public void Equalizer_WithoutGains_LeavesTheSoundUntouched()
        => Assert.Equal(Tone(700, 0.5, Rate), Filtered(new double[10], 700, 0.5));

    [Fact]
    public void Equalizer_FullBoostNeverClips()
    {
        var gains = Enumerable.Repeat(12.0, 10).ToArray();
        foreach (var hz in EqFilter.BandsHz) Assert.InRange(Filtered(gains, hz, 1).AsSpan(Rate).ToArray().Max(), 0, 0.9999f);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.003)]
    [InlineData(0.997)]
    public void Ring_KeepsToneWhileClocksDrift(double ratio)
    {
        var ring = new StereoRing(1 << 15);
        var source = Tone(1000, 0.5, Rate);
        var part = new float[960];
        double worst = 0;
        ring.Write(source.AsSpan(0, 960 * 4));
        for (int at = 960 * 4; at + 960 <= source.Length; at += 960)
        {
            Assert.Equal(480, ring.Read(part, ratio));
            ring.Write(source.AsSpan(at, 960));
            if (at < 960 * 60) worst = Math.Max(worst, Math.Abs(Rms(part) - 0.5 / Math.Sqrt(2)));
        }
        Assert.True(worst < 0.01, $"level moved by {worst}");
    }

    [Fact]
    public void Ring_RunsDryIntoSilence()
    {
        var ring = new StereoRing(1 << 10);
        ring.Write(Tone(1000, 0.5, 100));
        var part = Enumerable.Repeat(1f, 400).ToArray();
        Assert.Equal(97, ring.Read(part, 1));
        Assert.All(part[(97 * 2)..], v => Assert.Equal(0, v));
    }

    [Theory]
    // heard now, muted, silent output after the key, muted => what must be heard
    [InlineData(0.27f, false, 0.29f, false, 0.29f, false)] // louder
    [InlineData(0.27f, true, 0.29f, false, 0.29f, false)]  // louder also ends the silence
    [InlineData(0.27f, false, 0.25f, true, 0.25f, false)]  // quieter leaves the carrier muted
    [InlineData(0.27f, true, 0.25f, true, 0.25f, true)]
    [InlineData(0.27f, false, 0.27f, false, 0.27f, true)]  // the mute key
    [InlineData(0.27f, true, 0.27f, false, 0.27f, false)]
    [InlineData(0.27f, false, 0.27f, true, 0.27f, false)]  // nothing happened
    [InlineData(1f, false, 1f, false, 1f, false)]          // louder at full level must not mute
    [InlineData(1f, false, 0.98f, false, 1f, true)]        // the mute key at full level
    public void VolumeKeys_ReachTheRealOutput(float heard, bool heardMuted, float carrier, bool carrierMuted, float volume, bool muted)
        => Assert.Equal((volume, muted), Equalizer.AfterKey(heard, heardMuted, carrier, carrierMuted));

    [Fact]
    public void Volume_IsUndoneWithoutABurst()
    {
        var undo = new VolumeUndo();
        Assert.Equal(1, undo.Next(0), 3);
        // Turned down: the factor grows only after the louder sound has passed.
        for (int i = 0; i < 4; i++) Assert.Equal(1, undo.Next(-40), 3);
        Assert.Equal(100, undo.Next(-40), 1);
        // Turned up: it falls at once.
        Assert.Equal(1, undo.Next(0), 3);
    }

    [Fact]
    public void Monitor_NameIsReadFromItsEdid()
    {
        var edid = new byte[128];
        edid[54] = 1; // a timing, not a text
        new byte[] { 0, 0, 0, 0xFC, 0 }.CopyTo(edid, 72);
        Encoding.ASCII.GetBytes("M27UA\n       ").CopyTo(edid, 77);
        Assert.Equal("M27UA", MonitorSpeakers.NameIn(edid));
        Assert.Null(MonitorSpeakers.NameIn(new byte[128]));
    }

    [Theory]
    [InlineData(0, 0.4f, 0.4f)]
    [InlineData(-50, 0.4f, 0.2f)]
    [InlineData(100, 0f, 0.4f)]
    public void Balance_GoesBothWays(int balance, float left, float right)
    {
        var sides = AudioAndEqPlugin.SidesOf(0.4f, balance);
        Assert.Equal(left, sides.Left, 3);
        Assert.Equal(right, sides.Right, 3);
        Assert.Equal(balance, AudioAndEqPlugin.BalanceOf(sides.Left, sides.Right));
    }

    // Replies recorded from a mouse behind the ROG Omni receiver, without the report number.
    private static readonly byte[] DpiReply = Convert.FromHexString("120402000700070 00F000F001F001F003F003F00".Replace(" ", ""));
    private static readonly byte[] SettingsReply = Convert.FromHexString("12040000FFFFFFFFFFFFFFFF3305020000000000");
    private static readonly byte[] ProfileReply = Convert.FromHexString("120000000800070005070203 FFFF180003000000".Replace(" ", ""));
    private static readonly byte[] PowerReply = Convert.FromHexString("1207000056FF1EA60F0000010000000000000000");

    [Fact]
    public void AsusMouse_ReadsRecordedReplies()
    {
        var state = AsusMouse.Parse(DpiReply, SettingsReply, ProfileReply, PowerReply)!;
        Assert.Equal(new[] { 400, 800, 1600, 3200 }, state.Dpi);
        Assert.Equal((2, 1000, 12, false, (int?)86), (state.ActiveStage, state.PollingHz, state.DebounceMs, state.AngleSnapping, state.Battery));
        Assert.Equal(((int?)2, (int?)0), (state.Profile, state.SleepMinutes));
    }

    [Theory]
    [InlineData(0x33, true, 1000)]
    [InlineData(0x53, true, 4000)]
    [InlineData(0x63, true, 8000)] // these three were recorded with a ROG Polling Rate Booster
    [InlineData(0x03, true, 1000)]
    [InlineData(0x63, false, 1000)] // the booster was taken away
    [InlineData(0x73, true, null)]
    [InlineData(0x07, false, null)]
    public void AsusMouse_RateDependsOnTheBooster(int raw, bool hasBooster, int? hz)
    {
        var settings = (byte[])SettingsReply.Clone();
        settings[12] = (byte)raw;
        var state = AsusMouse.Parse(DpiReply, settings, ProfileReply, PowerReply, new byte[] { 0x7D, 0x20, 0x02, 0x00, (byte)(hasBooster ? 1 : 0), 0 });
        Assert.Equal(hz, state?.PollingHz);
        if (state != null) Assert.Equal(hasBooster, state.HasBooster);
    }

    // Recorded from a ROG Falchion RX Low Profile, without the report number.
    [Theory]
    [InlineData("12010000004102010114411A1000000000000000", 65, 3)]
    [InlineData("12010000004104010114411A1000000000000000", 65, 10)]
    [InlineData("120100000041FF010114411A1000000000000000", 65, 0)]
    [InlineData("12010000004107010114411A1000000000000000", null, null)] // a time that does not exist
    [InlineData("12010000004102010114001A1000000000000000", null, null)] // no charge: another model
    public void AsusKeyboard_ReadsChargeAndSleep(string reply, int? battery, int? minutes)
    {
        var state = AsusKeyboard.Parse(Convert.FromHexString(reply));
        Assert.Equal((battery, minutes), (state?.Battery, state?.SleepMinutes));
    }

    [Fact]
    public void FalchionKeys_FillTheKeyboardAndHaveTheirOwnCodes()
    {
        Assert.Equal(68, FalchionKeys.Keys.Count);
        foreach (var row in FalchionKeys.Keys.GroupBy(k => k.Row)) Assert.Equal(FalchionKeys.Columns, row.Sum(k => k.Width), 3);
        Assert.Equal(new[] { "Fn" }, FalchionKeys.Keys.Where(k => k.Code == 0).Select(k => k.Name));
        Assert.Equal(67, FalchionKeys.Keys.Where(k => k.Code != 0).Select(k => k.Code).Distinct().Count());
        var actions = FalchionKeys.Groups.SelectMany(g => g.Actions).ToList();
        Assert.Equal(actions.Count, actions.Select(a => a.Code).Distinct().Count());
        // Every key can be given back what is written on it, also by choosing it in the list.
        Assert.All(FalchionKeys.Keys.Where(k => k.Code != 0), k => Assert.Equal(k.Name, FalchionKeys.ActionOf(k.Code)?.Name));
    }

    [Fact]
    public void AsusKeyboard_AChangeCountsOnlyWhenItIsRepeated()
    {
        var reply = Convert.FromHexString("51204B00BB0000000000"); // recorded: Insert became "louder"
        Assert.True(AsusKeyboard.IsKept(reply, 0x4B, 0xBB));
        Assert.False(AsusKeyboard.IsKept(reply, 0x4B, 0x4B));
        Assert.False(AsusKeyboard.IsKept(reply, 0x4C, 0xBB));
        Assert.True(AsusKeyboard.IsKept(Convert.FromHexString("51204B00F00100000000"), 0x4B, 0x01F0));
    }

    [Fact]
    public void KeyActions_AreRememberedForEachProfile()
    {
        var settings = new AppSettings { KeyActions = { [2] = new() { [0x1E] = 0x3A } } };
        var again = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(settings))!;
        Assert.Equal(0x3A, again.KeyActions[2][0x1E]);
    }

    [Fact]
    public void AsusReceiver_TellsWhatIsPaired()
    {
        Assert.Equal(new[] { new AsusPairedDevice("Falchion RX LP", true, 0x1B06), new AsusPairedDevice("Keris II Ace", false, 0x1B18) }, AsusPaired.Parse(Convert.FromHexString("A0000200061B0204181B030500000000")));
        // A model this program does not know is still a keyboard or a mouse.
        Assert.Equal(new[] { new AsusPairedDevice("Миша ROG", false, 0x1234) }, AsusPaired.Parse(Convert.FromHexString("A00001003412030400000000")));
        Assert.Empty(AsusPaired.Parse(Convert.FromHexString("A00000000000000000000000")));
    }

    [Theory]
    [InlineData("Keris II Ace", "keris")]
    [InlineData("Falchion RX LP", "falchion")]
    [InlineData("Arctis Nova 5X", "nova5")]
    [InlineData("ROG Polling Rate Booster", "booster")]
    [InlineData("ROG Omni", null)]
    [InlineData("Миша", null)]
    [InlineData("Arctis Nova 7", null)]
    public void DevicePhoto_IsOnlyForModelsItShows(string name, string? file)
    {
        Assert.Equal(file == null ? null : $"pack://application:,,,/OmniControl;component/Assets/Devices/{file}.png", DevicePhotos.For(name));
        if (file != null) Assert.True(File.Exists(Path.Combine(Root(), "src", "OmniControl.App", "Assets", "Devices", $"{file}.png")));
    }

    [Fact]
    public void AsusMouse_WithAnotherLayout_IsNotTouched()
    {
        var older = (byte[])DpiReply.Clone();
        older[6] = 0x0F; // the second number is another level, not the other axis
        Assert.Null(AsusMouse.Parse(older, SettingsReply, ProfileReply, PowerReply));
    }

    [Fact]
    public void AsusMouse_LightCountsOnlyWhenTheMouseReportsItBack()
    {
        // Recorded before and after the change on a Keris II Ace.
        var old = Convert.FromHexString("120300000219FF00000000000000");
        var now = Convert.FromHexString("1203000002502F6BFF0000000000");
        Assert.False(AsusMouse.IsLight(old, 2, 80, 0x2F, 0x6B, 0xFF));
        Assert.True(AsusMouse.IsLight(now, 2, 80, 0x2F, 0x6B, 0xFF));
        Assert.False(AsusMouse.IsLight(now, 0xF0, 0, 0, 0, 0));
    }

    [Fact]
    public void NovaHeadset_ReadsWhatItKeeps()
    {
        var reply = new byte[64];
        (reply[0], reply[61], reply[62], reply[63]) = (0x20, 12, 3, 1);
        Assert.Equal(new NovaHeadsetSettings(12, 3, true), NovaHeadset.ParseSettings(reply));
        reply[62] = 11; // there are only ten steps
        Assert.Null(NovaHeadset.ParseSettings(reply));
        Assert.Null(NovaHeadset.ParseSettings(new byte[20]));
    }

    [Fact]
    public void BluetoothHeadset_IsFoundWithItsMicrophone()
    {
        const NAudio.CoreAudioApi.DeviceState off = NAudio.CoreAudioApi.DeviceState.Disabled, away = NAudio.CoreAudioApi.DeviceState.Unplugged, on = NAudio.CoreAudioApi.DeviceState.Active;
        var found = BluetoothHeadset.Choose(new[] { ("phone", "iPhone Hands-Free HF Audio", away, false), ("music", "SteelSeries Arctis Nova 5X", away, true), ("call", "SteelSeries Arctis Nova 5X", off, false) })!;
        Assert.Equal(("SteelSeries Arctis Nova 5X", "music", false, false), (found.Name, found.OutputId, found.IsConnected, found.IsCallModeOn));
        Assert.Equal(new[] { "call" }, found.CallIds);
        // The ones that play come first.
        Assert.Equal("b", BluetoothHeadset.Choose(new[] { ("a", "One", away, true), ("b", "Two", on, true) })!.OutputId);
        Assert.Null(BluetoothHeadset.Choose(new[] { ("phone", "iPhone Hands-Free HF Audio", away, false) }));
    }

    [Fact]
    public void NovaHeadset_ReadsStatus()
    {
        Assert.Equal(new NovaHeadsetState(true, 45, true), NovaHeadset.Parse(new byte[] { 0xB0, 0x03, 0, 45, 0x01 }));
        Assert.Equal(new NovaHeadsetState(false, null, false), NovaHeadset.Parse(new byte[] { 0xB0, 0x02, 0, 45, 0x01 }));
    }

    [Fact]
    public void LongBattery_RemembersWhatWasSetAcrossARestart()
    {
        var before = new AppSettings { BeforeBattery = new BeforeBattery(165, Guid.Parse("ded574b5-45a0-4f42-8737-46345c09c238"), 2, 30) };
        var after = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(before))!;
        Assert.Equal(before.BeforeBattery, after.BeforeBattery);
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}")!.BeforeBattery);
        // Recorded on an AORUS 16X, whose panel was driven by the NVIDIA card.
        Assert.True(LongBattery.IsNvidia(@"\\?\PCI#VEN_10DE&DEV_2860&SUBSYS_96011458&REV_A1#4&d3a5816&0&0008#{5b45201d-f2f2-4f3b-85bb-30ff1f953599}"));
        Assert.False(LongBattery.IsNvidia(@"\\?\PCI#VEN_8086&DEV_A78B&SUBSYS_96011458&REV_04#3&11583659&0&10#{5b45201d-f2f2-4f3b-85bb-30ff1f953599}"));
    }

    [Fact]
    public void ExternalMonitor_IsToldFromThePanelOfTheLaptop()
    {
        byte[] Path(uint technology, uint mode) { var p = new byte[ExternalMonitor.PathSize]; BitConverter.GetBytes(technology).CopyTo(p, 36); BitConverter.GetBytes(mode).CopyTo(p, 12); return p; }
        // An AORUS 16X with a monitor on HDMI: embedded DisplayPort is 11, HDMI is 5.
        var (panel, hdmi) = (Path(11, 1), Path(5, 0));
        var (own, outside) = ExternalMonitor.Split(hdmi.Concat(panel).ToArray());
        Assert.Equal(1, outside);
        Assert.Equal(panel, own);
        Assert.Equal((0, 1), (ExternalMonitor.Split(hdmi).Own.Length, ExternalMonitor.Split(hdmi).Outside));
        Assert.Equal(0, ExternalMonitor.Split(panel).Outside);
        Assert.True(ExternalMonitor.IsBuiltIn(0x80000000) && !ExternalMonitor.IsBuiltIn(10));

        // The panel stood right of the monitor; alone it has to be in the corner. The other mode stays as it is.
        var modes = new byte[2 * ExternalMonitor.ModeSize];
        foreach (int at in new[] { 0, ExternalMonitor.ModeSize }) { modes[at] = 1; BitConverter.GetBytes(3840).CopyTo(modes, at + 28); BitConverter.GetBytes(-200).CopyTo(modes, at + 32); }
        var moved = ExternalMonitor.AtCorner(modes, panel);
        Assert.Equal((0, 0), (BitConverter.ToInt32(moved, 64 + 28), BitConverter.ToInt32(moved, 64 + 32)));
        Assert.Equal(modes[..64], moved[..64]);
        Assert.Equal(modes, ExternalMonitor.AtCorner(modes, Path(11, 0xFFFFFFFF)));
    }

    [Fact]
    public void OpenRgb_CountsEveryLed()
    {
        var data = new MemoryStream();
        using var w = new BinaryWriter(data);
        void Text(string t) { w.Write((ushort)(t.Length + 1)); w.Write(Encoding.UTF8.GetBytes(t + "\0")); }
        w.Write(0u); w.Write(4);
        foreach (var t in new[] { "Keyboard", "about", "1.0", "serial", "HID" }) Text(t);
        w.Write((ushort)2); w.Write(0);
        foreach (var colours in new[] { 0, 3 }) { Text("Mode"); w.Write(new byte[36]); w.Write((ushort)colours); w.Write(new byte[colours * 4]); }
        w.Write((ushort)1); Text("Keys"); w.Write(new byte[16]); w.Write((ushort)8); w.Write(new byte[8]);
        w.Write((ushort)104);
        Assert.Equal(("Keyboard", 104), OpenRgbSdkPlugin.ParseController(data.ToArray()));
        Assert.Null(OpenRgbSdkPlugin.ParseController(data.ToArray()[..40]));
    }

    [Theory]
    [InlineData("32.0.16.2147", "621.47")]
    [InlineData("31.0.15.3742", "537.42")]
    public void Nvidia_VersionMatchesTheWindowsOne(string windows, string nvidia)
        => Assert.Equal(Version.Parse(nvidia), NvidiaDriver.InstalledVersion(windows));

    [Fact]
    public void Nvidia_FindsOnlyTheExactCard()
    {
        const string xml = """
            <LookupValueSearch><LookupValues>
            <LookupValue ParentID="127"><Name>GeForce RTX 4070</Name><Value>1015</Value></LookupValue>
            <LookupValue ParentID="129"><Name>GeForce RTX 4070 Laptop GPU</Name><Value>1006</Value></LookupValue>
            </LookupValues></LookupValueSearch>
            """;
        Assert.Equal(("129", "1006"), NvidiaDriver.FindProduct(xml, "NVIDIA GeForce RTX 4070 Laptop GPU"));
        Assert.Null(NvidiaDriver.FindProduct(xml, "NVIDIA GeForce RTX 9999"));
    }

    [Theory]
    [InlineData("https://us.download.nvidia.com/Windows/621.47/file.exe", true)]
    [InlineData("http://us.download.nvidia.com/file.exe", false)]
    [InlineData("https://nvidia.com.example.org/file.exe", false)]
    public void Nvidia_DownloadsOnlyFromItsOwnSite(string url, bool allowed)
        => Assert.Equal(allowed, NvidiaDriver.ParseAnswer($$$"""{"IDS":[{"downloadInfo":{"Version":"621.47","Name":"Game%20Ready","DownloadURL":"{{{url}}}"}}]}""") != null);

    [Fact]
    public async Task Download_ContinuesWhereItStopped()
    {
        var content = new byte[300_000];
        new Random(1).NextBytes(content);
        string url = "http://localhost:51873/driver/", part = Path.GetTempFileName();
        using var server = new HttpListener();
        server.Prefixes.Add(url);
        server.Start();
        string? asked = null;
        var serve = Task.Run(async () =>
        {
            var call = await server.GetContextAsync();
            asked = call.Request.Headers["Range"];
            int from = int.Parse(asked!["bytes=".Length..^1]);
            call.Response.StatusCode = 206;
            call.Response.ContentLength64 = content.Length - from;
            await call.Response.OutputStream.WriteAsync(content.AsMemory(from));
            call.Response.Close();
        });
        try
        {
            await File.WriteAllBytesAsync(part, content[..100_000]);
            await NvidiaDriver.DownloadAsync(url, part, null, CancellationToken.None);
            await serve;
            Assert.Equal("bytes=100000-", asked);
            Assert.Equal(content, await File.ReadAllBytesAsync(part));
        }
        finally { File.Delete(part); }
    }

    [Fact]
    public void Signature_OfAnotherCompany_IsRefused()
    {
        string signed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "dotnet.exe");
        if (!File.Exists(signed)) return;
        Assert.True(NvidiaDriver.HasValidSignature(signed));
        Assert.False(NvidiaDriver.IsSignedByNvidia(signed));
        Assert.False(NvidiaDriver.HasValidSignature(typeof(DeviceTests).Assembly.Location));
    }

    // Recorded on an AORUS 16X while the processor was loaded.
    [Theory]
    [InlineData(16647, 1857)]
    [InlineData(6408, 2073)]
    [InlineData(48650, 2750)]
    [InlineData(4106, 2576)]
    [InlineData(0, 0)]
    public void FanSpeed_IsReadHighByteFirst(int raw, int rpm) => Assert.Equal(rpm, GigabyteLaptopPlugin.Rpm(raw, isLowByteFirst: false));

    [Theory]
    [InlineData(57, 25)]
    [InlineData(89, 39)]
    [InlineData(229, 100)]
    public void FanDuty_UsesTheScaleOfTheController(int raw, int percent) => Assert.Equal(percent, GigabyteLaptopPlugin.Percent(raw));

    [Fact]
    public void QuietFans_NeverStopAndCoolAHotLaptopFully()
    {
        var table = FanTable.Fill(FanTable.Quiet);
        Assert.Equal(FanTable.Steps, table.Count);
        double Percent(byte speed) => speed * 100 / FanTable.FullSpeed;
        Assert.All(table, t => Assert.InRange(Percent(t.Speed), 20, 100));
        Assert.All(table.Where(t => t.Temperature <= 65), t => Assert.InRange(Percent(t.Speed), 20, 32));
        Assert.All(table.Where(t => t.Temperature >= 86), t => Assert.InRange(Percent(t.Speed), 60, 100));
        Assert.Equal(((byte)90, (byte)229), table[^1]);
        // A cold laptop has a speed too.
        Assert.Equal(0, table[0].Temperature);
        // Quieter than what the laptop came with, wherever it is not hot.
        (int At, int Speed)[] factory = { (0, 57), (50, 68), (53, 80), (56, 91), (59, 103), (62, 114), (65, 125), (68, 137), (71, 148), (74, 160) };
        Assert.All(factory, f => Assert.True(table.Last(t => t.Temperature <= f.At).Speed < f.Speed));
        Assert.All(table.Zip(table.Skip(1)), p => Assert.True(p.Second.Speed >= p.First.Speed && p.Second.Temperature > p.First.Temperature));
    }

    [Fact]
    public void EveryProfileBlowsMoreThanTheOneBeforeAndAllCoolAHotLaptop()
    {
        double At(PerformanceProfile profile, int temperature) => FanTable.TableFor(profile).Last(t => t.Temperature <= temperature).Speed * 100 / FanTable.FullSpeed;
        var order = new[] { PerformanceProfile.Silent, PerformanceProfile.Balanced, PerformanceProfile.Performance, PerformanceProfile.Turbo };
        for (int t = 40; t <= 84; t += 4)
            Assert.All(order.Zip(order.Skip(1)), p => Assert.True(At(p.First, t) < At(p.Second, t) || At(p.First, t) == 100, $"{p.First} and {p.Second} at {t}"));
        foreach (var profile in order)
        {
            var table = FanTable.TableFor(profile);
            Assert.Equal(FanTable.Steps, table.Count);
            Assert.All(table.Zip(table.Skip(1)), p => Assert.True(p.Second.Speed >= p.First.Speed && p.Second.Temperature > p.First.Temperature));
            Assert.Equal(100, At(profile, 90));
        }
        // Opening a program warms the processor for a moment; the calm modes stay where they are hardly heard.
        for (int t = 40; t <= 76; t += 2) Assert.InRange(At(PerformanceProfile.Balanced, t), 20, 31);
        // Above that no step is a leap.
        foreach (var profile in new[] { PerformanceProfile.Silent, PerformanceProfile.Balanced })
            Assert.All(FanTable.TableFor(profile).Zip(FanTable.TableFor(profile).Skip(1)), p => Assert.True(p.Second.Speed - p.First.Speed <= 0.2 * FanTable.FullSpeed));
        // Games keep a reserve below the top, turbo is nearly there from the beginning.
        Assert.InRange(At(PerformanceProfile.Performance, 76), 50, 70);
        Assert.True(At(PerformanceProfile.Turbo, 40) >= 75);
    }

    [Fact]
    public void Balance_IsAFewStepsAwayFromFullSpeed()
    {
        // The laptop takes one step at a time, whatever the temperature is.
        var table = FanTable.TableFor(PerformanceProfile.Balanced);
        Assert.Equal((0, 27), ((int)table[0].Temperature, GigabyteLaptopPlugin.Percent(table[0].Speed)));
        Assert.Equal(6, table.TakeWhile(t => t.Speed < FanTable.FullSpeed).Count());
        Assert.Equal((90, 229), ((int)table[6].Temperature, (int)table[6].Speed));
        Assert.True(table[^1].Temperature <= 100);
        // Never less air than any curve must give a hot laptop.
        Assert.All(new[] { (75, 20), (80, 30), (85, 50), (90, 100) }, least => Assert.True(GigabyteLaptopPlugin.Percent(table.Last(t => t.Temperature <= least.Item1).Speed) >= least.Item2));
    }

    [Fact]
    public void OwnFanCurve_IsMadeSafe()
    {
        // Drawn downwards and too weak at the end.
        var table = FanTable.Fill(new FanCurvePoint[] { new(40, 60), new(60, 30), new(75, 40), new(85, 50), new(95, 60) });
        Assert.All(table.Zip(table.Skip(1)), p => Assert.True(p.Second.Speed >= p.First.Speed && p.Second.Temperature > p.First.Temperature));
        Assert.Equal(229, table[^1].Speed);
        // The curve the program begins with keeps its ends.
        var own = FanTable.Fill(new AppSettings().CustomFanCurve);
        Assert.Equal((0, 57), ((int)own[0].Temperature, (int)own[0].Speed));
        Assert.Equal((90, 229), ((int)own[^1].Temperature, (int)own[^1].Speed));
        // All points at one temperature still give fifteen different steps, and none above a hundred degrees.
        var hot = FanTable.Fill(new FanCurvePoint[] { new(100, 100), new(100, 100) });
        Assert.Equal(FanTable.Steps, hot.Select(t => t.Temperature).Distinct().Count());
        Assert.True(hot[^1].Temperature <= 100);
    }

    [Theory]
    [InlineData(0, 97, 100)] // the limit is off, whatever number is left there
    [InlineData(4, 80, 80)]
    [InlineData(4, 1, null)]
    [InlineData(null, 80, null)]
    public void ChargeLimit_CountsOnlyWhenItIsOn(int? policy, int? stop, int? limit) => Assert.Equal(limit, GigabyteLaptopPlugin.ChargeLimit(policy, stop));

    private static string GuardFile() => Path.Combine(Directory.CreateTempSubdirectory().FullName, "guard.json");

    [Fact]
    public void Bios_TouchpadCommandCanNeverBeSent()
    {
        var guard = new BiosGuard(GuardFile());
        Assert.False(guard.MaySend("SetTouchPad"));
        Assert.True(guard.MaySend("SetChargeStop"));
        // Every command in the laptop module has to be on the list.
        string source = File.ReadAllText(Path.Combine(Root(), "src", "OmniControl.Plugins.Gigabyte", "GigabyteLaptopPlugin.cs"));
        var used = System.Text.RegularExpressions.Regex.Matches(source, "InvokeSet(?:Byte|Named)Async\\(\"(\\w+)\"").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.NotEmpty(used);
        Assert.Empty(used.Except(BiosGuard.Allowed));
    }

    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "OmniControl.sln"))) folder = folder.Parent;
        return folder.FullName;
    }

    [Fact]
    public void Bios_CommandThatCutThePowerIsBlocked()
    {
        string file = GuardFile();
        new BiosGuard(file).Before("SetFanIndexValue"); // the power goes here
        var next = new BiosGuard(file, () => DateTime.UtcNow.AddMinutes(1));
        next.Load();
        Assert.Equal("SetFanIndexValue", next.Blamed);
        Assert.False(next.MaySend("SetFanIndexValue"));
        Assert.True(next.MaySend("SetChargeStop"));
        // It stays blocked, but is reported only once.
        var later = new BiosGuard(file, () => DateTime.UtcNow.AddMinutes(2));
        later.Load();
        Assert.Null(later.Blamed);
        Assert.False(later.MaySend("SetFanIndexValue"));
    }

    [Fact]
    public void Bios_CommandIsNotBlamedWithoutARestart()
    {
        string file = GuardFile();
        new BiosGuard(file).Before("SetFixedFanStatus"); // only the program was closed
        var next = new BiosGuard(file, () => DateTime.UtcNow.AddHours(-1));
        next.Load();
        Assert.True(next.MaySend("SetFixedFanStatus"));

        next.Before("SetFixedFanStatus");
        next.Survived();
        var restarted = new BiosGuard(file, () => DateTime.UtcNow.AddMinutes(1));
        restarted.Load();
        Assert.Null(restarted.Blamed);
    }

    [Fact]
    public void LowCharge_IsToldOncePerLevel()
    {
        var watch = new ChargeWatch();
        Assert.False(watch.ShouldTell("mouse", 45));
        Assert.True(watch.ShouldTell("mouse", 20));
        Assert.False(watch.ShouldTell("mouse", 22)); // the reading wavers
        Assert.False(watch.ShouldTell("mouse", 19));
        Assert.True(watch.ShouldTell("headset", 8)); // each device on its own
        Assert.True(watch.ShouldTell("mouse", 10));
        Assert.False(watch.ShouldTell("mouse", 5));
        Assert.False(watch.ShouldTell("mouse", 9, isCharging: true));
        Assert.True(watch.ShouldTell("mouse", 9)); // unplugged while still empty
        Assert.False(watch.ShouldTell("mouse", 80));
        Assert.True(watch.ShouldTell("mouse", 18));
    }

    [Theory]
    [InlineData("Headphones (SteelSeries Arctis Nova 5X)", "Arctis Nova 5X")]
    [InlineData("Speakers (Realtek(R) Audio)", "Realtek(R) Audio")]
    [InlineData("Line", "Line")]
    public void DeviceName_IsShortened(string name, string expected) => Assert.Equal(expected, MainViewModel.ShortName(name));
}
