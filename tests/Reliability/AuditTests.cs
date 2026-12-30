using System.IO;
using System.Text.Json;
using OmniControl.App.Controls;
using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using OmniControl.Core.Services;
using OmniControl.Plugins.Gigabyte;
using OmniControl.Plugins.HardwareGeneric;
using OmniControl.Plugins.Peripherals;
using OmniControl.Plugins.Peripherals.Audio;
using Xunit;

namespace OmniControl.Tests.Reliability;

/// <summary>What an outside review of 1.36 has found.</summary>
[Collection("settings folder")]
public class AuditTests : IDisposable
{
    private readonly string? _before = SettingsService.OtherFolder;
    private readonly string _folder = Sandbox.Folder();
    public AuditTests() => SettingsService.OtherFolder = _folder;
    public void Dispose() => SettingsService.OtherFolder = _before;

    private string Guard => Path.Combine(_folder, "guard.json");
    private static DateTime Later => DateTime.UtcNow.AddMinutes(1);

    [Fact]
    public async Task Settings_TwoSavesAtOnceLoseNothing()
    {
        var settings = new SettingsService();
        settings.Save();
        using var stop = new CancellationTokenSource();
        var other = Task.Run(() => { while (!stop.IsCancellationRequested) { settings.Save(); Thread.Sleep(1); } });
        int lost = 0;
        for (int i = 0; i < 100; i++)
        {
            settings.Current.LastFixedFanPercent = i;
            settings.Save();
            if (JsonSerializer.Deserialize<AppSettings>(ReadShared(settings.SettingsFilePath))!.LastFixedFanPercent != i) lost++;
        }
        stop.Cancel();
        await other;
        Assert.Equal(0, lost);
    }

    private static string ReadShared(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }

    [Fact]
    public void Guard_PowerLostWhileWritingKeepsTheBlockedCommands()
    {
        new BiosGuard(Guard).Before("SetChargeStop");
        var blamed = new BiosGuard(Guard, () => Later);
        blamed.Load();
        Assert.False(blamed.MaySend("SetChargeStop"));
        // Half a note is all that was written when the power went.
        File.WriteAllText(Guard + ".new", "{\"Pending\":\"SetFanInd");
        var next = new BiosGuard(Guard, () => Later);
        next.Load();
        Assert.False(next.MaySend("SetChargeStop"));
        Assert.Null(next.Blamed);
    }

    [Fact]
    public void Guard_AWholeDraftIsTheNewerNote()
    {
        // Written to the disk, but the power went before it took the place of the old one.
        var guard = new BiosGuard(Guard);
        guard.Before("SetChargePolicy");
        guard.Survived();
        File.WriteAllText(Guard + ".new", JsonSerializer.Serialize(new { Pending = "SetChargeStop", SentAt = DateTime.UtcNow, Blocked = Array.Empty<string>() }));
        var next = new BiosGuard(Guard, () => Later);
        next.Load();
        Assert.Equal("SetChargeStop", next.Blamed);
        Assert.False(File.Exists(Guard + ".new"));
    }

    [Fact]
    public void Guard_ASurvivedCommandIsNotBlamedBecauseTheFileWasBusy()
    {
        var guard = new BiosGuard(Guard);
        Assert.True(guard.Before("SetChargeStop"));
        using (new FileStream(Guard, FileMode.Open, FileAccess.Read, FileShare.Read)) guard.Survived();
        guard.Survived(); // the program says so once more when it ends
        var next = new BiosGuard(Guard, () => Later);
        next.Load();
        Assert.Null(next.Blamed);
    }

    [Fact]
    public void Guard_ACommandThatCouldNotBeNotedIsNotBlamed()
    {
        var guard = new BiosGuard(Guard);
        Assert.True(guard.Before("SetChargePolicy"));
        guard.Survived();
        using (new FileStream(Guard, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.False(guard.Before("SetChargeStop"));
        var next = new BiosGuard(Guard, () => Later);
        next.Load();
        Assert.Null(next.Blamed);
    }

    [Fact]
    public async Task Pump_LetsGoOfItsSignalAndMayBeClosedTwice()
    {
        var pump = new AudioPump("no such device", "neither", new double[10]);
        await Assert.ThrowsAnyAsync<Exception>(pump.StartAsync);
        Assert.True(SpinWait.SpinUntil(() => !pump.IsAlive, 2000));
        pump.Dispose();
        pump.Dispose();
        var signal = (ManualResetEvent)typeof(AudioPump).GetField("_stop", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(pump)!;
        Assert.True(signal.SafeWaitHandle.IsClosed);
    }

    [Fact]
    public void FanChart_AClosedOneIsForgotten()
    {
        var points = new[] { new FanPoint(40, 30), new FanPoint(80, 90) };
        bool gone = false;
        var thread = new Thread(() =>
        {
            WeakReference Make() => new(new FanCurveChart { Points = points });
            var weak = Make();
            for (int i = 0; i < 5 && weak.IsAlive; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            gone = !weak.IsAlive;
            System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.True(gone, "every visit to the page of the fans leaves a chart in memory");
        GC.KeepAlive(points);
    }

    private sealed class Levels(List<string> written) : Observable
    {
        public void Pick(int level, int dpi, string? slot) { int shown = 0; Set(ref shown, dpi, () => { lock (written) written.Add($"{level}:{dpi}"); return true; }, slot: slot); }
    }

    [Fact]
    public async Task Dpi_TwoLevelsChangedQuicklyAreBothWritten()
    {
        var written = new List<string>();
        var levels = new Levels(written);
        levels.Pick(0, 800, "Dpi 0");
        levels.Pick(0, 850, "Dpi 0"); // the slider still moves
        levels.Pick(1, 1600, "Dpi 1");
        await Task.Delay(700);
        lock (written) Assert.Equal(new[] { "0:850", "1:1600" }, written.Order());
    }

    [Fact]
    public void Buttons_TheUsualActionIsNothingToCatch()
    {
        var wanted = AccessoryInput.Wanted(new Dictionary<Gesture, GestureAction>
        {
            [Gesture.Back] = GestureAction.Standard, [Gesture.Forward] = GestureAction.Precision, [Gesture.Middle] = GestureAction.Precision,
            [Gesture.Louder] = GestureAction.Next, [(Gesture)99] = GestureAction.Play
        });
        Assert.Equal(new[] { Gesture.Forward, Gesture.Louder }, wanted.Keys.Order());
    }

    [Theory]
    [InlineData(5, ExternalMonitor.Outcome.Denied)] // the lock screen: wait for the user
    [InlineData(87, ExternalMonitor.Outcome.Failed)]
    public void Monitor_ALockedWindowsIsWaitedFor(int error, ExternalMonitor.Outcome outcome) => Assert.Equal(outcome, ExternalMonitor.Told(error));

    [Fact]
    public void Guard_ACleanDraftIsPromotedAndNeverRevertsToOldPending()
    {
        var guard = new BiosGuard(Guard);
        Assert.True(guard.Before("SetChargeStop"));
        // Simulate power loss after writing Survived() draft but before File.Move.
        File.WriteAllText(Guard + ".new", JsonSerializer.Serialize(new { Pending = (string?)null, SentAt = DateTime.UtcNow, Blocked = Array.Empty<string>() }));
        var loaded = new BiosGuard(Guard, () => Later);
        loaded.Load();
        Assert.Null(loaded.Blamed);
        Assert.False(File.Exists(Guard + ".new"));
        // Next reboot must still see Pending == null even if a later write fails.
        var after = new BiosGuard(Guard, () => Later);
        after.Load();
        Assert.Null(after.Blamed);
    }

    [Fact]
    public void StereoRing_ClearNeverLeaksPreviousAudioIntoCatmullRom()
    {
        var ring = new StereoRing(64);
        var loud = Enumerable.Repeat(1.0f, 32).ToArray();
        ring.Write(loud);
        ring.Clear();
        var silence = new float[20];
        ring.Write(silence);
        var output = new float[8];
        int read = ring.Read(output, 1.004);
        Assert.True(read > 0);
        Assert.All(output, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void LightController_DoesNotReopenPipeAfterDispose()
    {
        int opens = 0;
        var controller = new LightController(() => { opens++; return null; });
        controller.Dispose();
        Assert.False(controller.Send(new byte[9]));
        Assert.Equal(0, opens);
    }

    [Fact]
    public async Task GenericHardware_SilentFallsBackToBalancedOnModernStandby()
    {
        var balanced = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
        var chosen = new List<Guid>();
        using var plugin = new GenericHardwarePlugin
        {
            ChoosePlan = plan => { chosen.Add(plan); return plan == balanced ? 0u : 1u; }
        };
        Assert.True(await plugin.SetPerformanceProfileAsync(PerformanceProfile.Silent));
        Assert.Equal(balanced, chosen.Last());
    }

    [Fact]
    public void ProcessorPower_DoubleDisposeIsSafe()
    {
        var power = new ProcessorPower();
        power.Dispose();
        power.Dispose();
        Assert.Null(power.Read());
    }

    [Fact]
    public async Task UniversalPeripherals_DisabledPluginSkipsScan()
    {
        using var plugin = new UniversalPeripheralsPlugin { IsEnabled = false };
        Assert.Empty(await plugin.ScanPeripheralsAsync());
    }
}
