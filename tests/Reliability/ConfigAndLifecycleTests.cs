using System.Collections;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using OmniControl.App.Controls;
using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using OmniControl.Core.Services;
using OmniControl.Plugins.Rgb;
using Xunit;

namespace OmniControl.Tests.Reliability;

/// <summary>The folder of the settings is common to the whole program, so these run alone.</summary>
[CollectionDefinition("settings folder", DisableParallelization = true)]
public class SettingsFolder;

/// <summary>Broken settings, the tray and sleep. Every file is in a folder of its own.</summary>
[Collection("settings folder")]
public class ConfigAndLifecycleTests : IDisposable
{
    private readonly string? _before = SettingsService.OtherFolder;
    private readonly string _folder = Sandbox.Folder();
    private string FilePath => Path.Combine(_folder, "settings.json");
    public ConfigAndLifecycleTests() => SettingsService.OtherFolder = _folder;
    public void Dispose() => SettingsService.OtherFolder = _before;

    private static readonly string Full = JsonSerializer.Serialize(new AppSettings { LastProfile = PerformanceProfile.Turbo, LastRgbHex = "#123456" });
    public static TheoryData<string> BrokenFiles => new() { "", " ", "{", "[]", "42", "\"text\"", "garbage", "<html></html>", "\0\0\0\0\0\0\0\0", Full[..(Full.Length / 2)], Full[..^1], """{"LastProfile":"Turbo"}""", """{"PollingIntervalMs":"fast"}""" };

    [Theory, MemberData(nameof(BrokenFiles))]
    public void Settings_ABrokenFileGivesSafeDefaultsAndIsKeptAside(string content)
    {
        File.WriteAllText(FilePath, content);
        var settings = new SettingsService();
        var loaded = settings.Load();
        Assert.Equal((PerformanceProfile.Balanced, FanControlMode.Auto, 5, 2000), (loaded.LastProfile, loaded.LastFanMode, loaded.CustomFanCurve.Count, loaded.PollingIntervalMs));
        Assert.Equal(content, File.ReadAllText(FilePath + ".broken"));
        settings.Save();
        Assert.Equal(PerformanceProfile.Balanced, new SettingsService().Load().LastProfile);
    }

    [Fact]
    public void Settings_NoFileAndNoFolderAreNoProblem()
    {
        Directory.Delete(_folder, true);
        var settings = new SettingsService();
        Assert.Equal(PerformanceProfile.Balanced, settings.Load().LastProfile);
        settings.Current.LastProfile = PerformanceProfile.Silent;
        settings.Save();
        Assert.Equal(PerformanceProfile.Silent, new SettingsService().Load().LastProfile);
    }

    [Fact]
    public void Settings_AnInterruptedSaveLeavesTheOldFile()
    {
        File.WriteAllText(FilePath, Full);
        File.WriteAllText(FilePath + ".new", Full[..20]); // the power went while the draft was written
        Assert.Equal(PerformanceProfile.Turbo, new SettingsService().Load().LastProfile);
    }

    public static TheoryData<string> Containers
    {
        get
        {
            var all = new TheoryData<string>();
            foreach (var p in typeof(AppSettings).GetProperties().Where(p => p.PropertyType != typeof(string) && typeof(IEnumerable).IsAssignableFrom(p.PropertyType))) all.Add(p.Name);
            return all;
        }
    }

    [Theory, MemberData(nameof(Containers))]
    public void Settings_ANullInsteadOfAListDoesNotReachTheProgram(string property)
    {
        File.WriteAllText(FilePath, $"{{\"{property}\":null}}");
        var loaded = new SettingsService().Load();
        Assert.True(typeof(AppSettings).GetProperty(property)!.GetValue(loaded) != null, $"{property} is null after loading");
    }

    [Theory]
    [InlineData("EnabledPlugins")] [InlineData("CustomFanCurve")] [InlineData("LightLooks")] [InlineData("LightSpeeds")]
    public void Settings_WithANullTheProgramStillStarts(string property)
    {
        // The same steps as in the constructor of the window's model, with modules that exist only here.
        File.WriteAllText(FilePath, $"{{\"{property}\":null}}");
        var settings = new SettingsService();
        settings.Load();
        var error = Record.Exception(() =>
        {
            using var manager = new PluginManager(settings);
            manager.Register(new OmniControl.Plugins.Drivers.WindowsDriverUpdatePlugin());
            var vm = Sandbox.Window(("_settingsService", settings), ("_pluginManager", manager));
            typeof(MainViewModel).GetMethod("RestoreSavedControls", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(vm, null);
        });
        Assert.True(error == null, $"{(error as TargetInvocationException)?.InnerException?.GetType().Name ?? error?.GetType().Name} while the program starts, every time, until the file is deleted by hand");
    }

    [Fact]
    public void Settings_ImpossibleNumbersStillStartThePage()
    {
        File.WriteAllText(FilePath, """{"LastProfile":99,"LastFanMode":77,"LastFixedFanPercent":-500,"LastRgbEffect":200,"LastRgbBrightness":99999,"LastRgbHex":"pink","PollingIntervalMs":-1,"BatteryChargeLimit":3}""");
        var settings = new SettingsService();
        settings.Load();
        var draft = new LightDraft(() => settings.Current);
        Assert.InRange(draft.Brightness, 0, 100);
        Assert.Contains(draft.Effect, LightOption.All.Select(o => o.Mode));
    }

    [Fact]
    public void Settings_AFileThatIsBusyForAMomentIsNotLost()
    {
        // An antivirus or a backup holds the file while the program starts with Windows.
        File.WriteAllText(FilePath, Full);
        var settings = new SettingsService();
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None)) settings.Load();
        settings.Save(); // the first change of anything
        Assert.True(File.ReadAllText(FilePath).Contains("#123456") || File.Exists(FilePath + ".broken"), "all settings of the user were replaced with the defaults and no copy was kept");
    }

    // ===== Tray =====

    [Fact]
    public void Tray_SensorsRestWhenNobodyLooks()
    {
        var settings = new SettingsService();
        using var manager = new PluginManager(settings);
        var vm = Sandbox.Window(("_settingsService", settings), ("_pluginManager", manager), ("_isReady", true));
        System.Timers.Timer? Timer() => (System.Timers.Timer?)Sandbox.Field("_pollTimer").GetValue(vm);
        vm.IsWatched = true;
        var first = Timer();
        Assert.True(first!.Enabled);
        vm.UpdatePollingInterval(5);
        Assert.Equal(1000, Timer()!.Interval);
        Assert.False(first.Enabled); // the old one does not go on beside the new
        vm.IsWatched = false;
        Assert.Null(Timer());
    }

    private static T OnWindowThread<T>(Func<T> work)
    {
        T result = default!; Exception? error = null;
        var thread = new Thread(() => { try { result = work(); } catch (Exception e) { error = e; } finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        return error == null ? result : throw error;
    }
    private static void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    [Theory]
    [InlineData("hidden")] [InlineData("minimized")]
    public void Tray_ThePictureOfTheKeyboardStopsMoving(string how)
    {
        var (before, after) = OnWindowThread(() =>
        {
            var picture = new KeyboardPreview { Keyboard = new LightKeyboard("", new KeyboardSize(330, 110, 110), null), Light = new LightState("#FF0000", 100, RgbEffectMode.ColorCycle) };
            var window = new Window { Content = picture, Width = 300, Height = 200, Left = -5000, ShowInTaskbar = false, ShowActivated = false };
            var timer = (DispatcherTimer)typeof(KeyboardPreview).GetField("_timer", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(picture)!;
            window.Show(); Settle();
            bool moves = timer.IsEnabled;
            if (how == "hidden") window.Hide(); else window.WindowState = WindowState.Minimized;
            Settle();
            bool still = timer.IsEnabled;
            window.Close();
            return (moves, still);
        });
        Assert.True(before);
        Assert.False(after, $"with the window {how} the picture is still drawn fifteen times a second");
    }

    [Fact]
    public void Tray_AClosedPictureIsForgotten()
    {
        var gone = OnWindowThread(() =>
        {
            WeakReference Make()
            {
                var picture = new KeyboardPreview { Keyboard = new LightKeyboard("", new KeyboardSize(330, 110, 110), null), Light = new LightState("#FF0000", 100, RgbEffectMode.ColorCycle) };
                var window = new Window { Content = picture, Width = 300, Height = 200, Left = -5000, ShowInTaskbar = false, ShowActivated = false };
                window.Show(); Settle(); window.Content = null; Settle(); window.Close();
                return new WeakReference(picture);
            }
            var weak = Make();
            for (int i = 0; i < 5 && weak.IsAlive; i++) { Settle(); GC.Collect(); GC.WaitForPendingFinalizers(); }
            return !weak.IsAlive;
        });
        Assert.True(gone, "a running timer keeps the picture and its window in memory");
    }

    // ===== Sleep =====

    [Fact]
    public async Task Sleep_ALampThatWasLostIsReportedAndPlaysAfterItReturns()
    {
        var clock = new LampFrameClock(10);
        bool isAwake = true;
        var lost = new TaskCompletionSource();
        var first = clock.Join(_ => { if (!Volatile.Read(ref isAwake)) throw new IOException("asleep"); }, () => { }, keyboard: true, () => lost.TrySetResult());
        Assert.True(await first.FirstFrame);
        Volatile.Write(ref isAwake, false);
        await lost.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(first.IsPlaying);
        Volatile.Write(ref isAwake, true);
        using var again = clock.Join(_ => { }, () => { }, keyboard: true);
        Assert.True(await again.FirstFrame.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void Sleep_AnEffectGoesOnAfterALongPause()
    {
        // The clock of Windows jumps by the time of the sleep; colours stay in range and speed changes keep the frame.
        var brush = new LightBrush(new LightState("#FF0000", 100, RgbEffectMode.ColorCycle) { Speed = new LightSpeed(185) });
        foreach (double hours in new[] { 0.0, 8, 24 * 49.8, 24 * 365 }) Assert.NotEqual(default, brush.At(hours * 3600, 20, 5));
        var speed = new LightSpeed(150).ChangeTo(60, 1e7);
        Assert.Equal(new LightSpeed(150).At(1e7), speed.At(1e7), 3);
    }
}
