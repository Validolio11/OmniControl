using System.Xml.Linq;
using OmniControl.Core.Models;
using OmniControl.Core.Plugins;
using OmniControl.Core.Services;
using OmniControl.Plugins.Rgb;
using System.IO;
using Xunit;

namespace OmniControl.Tests;

/// <summary>Things that made the program disappear or stand still without a word.</summary>
public class StayingAliveTests
{
    private const string Exe = @"D:\Tools & Co\OmniControl.exe";

    // What "schtasks /Create /SC ONLOGON" makes: ended on battery and after three days.
    private const string OldTask = """
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Settings><DisallowStartIfOnBatteries>true</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>true</StopIfGoingOnBatteries></Settings>
          <Actions><Exec><Command>"d:\tools &amp; co\omnicontrol.exe"</Command><Arguments>--minimized</Arguments></Exec></Actions>
        </Task>
        """;

    [Fact]
    public void AutoStart_AnOldTaskIsFoundAndTheNewOneStays()
    {
        Assert.True(AutoStart.NeedsRepair(OldTask, Exe));
        Assert.True(AutoStart.NeedsRepair(OldTask.Replace("true</", "false</"), Exe)); // still ends after three days
        Assert.False(AutoStart.NeedsRepair(AutoStart.Describe(Exe, @"PC\Іван"), Exe));
        Assert.False(AutoStart.NeedsRepair(OldTask, @"C:\Other\OmniControl.exe"));
        Assert.False(AutoStart.NeedsRepair("ERROR: The system cannot find the file specified.", Exe));
    }

    [Fact]
    public void AutoStart_DescribesATaskThatRunsOnBatteryWithoutAnEnd()
    {
        var task = XElement.Parse(AutoStart.Describe(Exe, @"PC\Іван"));
        string Value(string name) => task.Descendants().Single(e => e.Name.LocalName == name).Value;
        Assert.Equal(("false", "false", "PT0S"), (Value("DisallowStartIfOnBatteries"), Value("StopIfGoingOnBatteries"), Value("ExecutionTimeLimit")));
        Assert.Equal((Exe, "--minimized", "HighestAvailable"), (Value("Command"), Value("Arguments"), Value("RunLevel")));
    }

    [Fact]
    public void StartTask_HasNoTriggerAndOpensTheWindow()
    {
        var task = XElement.Parse(AutoStart.Describe(Exe, @"PC\Іван", "--show", isAtLogon: false));
        string Value(string name) => task.Descendants().Single(e => e.Name.LocalName == name).Value;
        Assert.Empty(task.Descendants().Single(e => e.Name.LocalName == "Triggers").Elements());
        Assert.Equal(("--show", "HighestAvailable", Exe), (Value("Arguments"), Value("RunLevel"), Value("Command")));
    }

    [Fact]
    public void AutoStart_AFileThatAnyoneMayReplaceIsMovedFirst()
    {
        Assert.False(AutoStart.IsProtected(Exe));
        Assert.True(AutoStart.IsProtected(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OmniControl", "OmniControl.exe")));
        Assert.False(AutoStart.IsProtected(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + "X\\OmniControl.exe"));
        string from = Reliability.Sandbox.Folder(), home = Path.Combine(Reliability.Sandbox.Folder(), "OmniControl"), exe = Path.Combine(from, "OmniControl.exe");
        File.WriteAllText(exe, "one");
        Assert.Equal(Path.Combine(home, "OmniControl.exe"), AutoStart.Settle(exe, home));
        File.WriteAllText(exe, "two");
        Assert.Equal("two", File.ReadAllText(AutoStart.Settle(exe, home)!));
        Assert.Single(Directory.GetFiles(home));
        // The copy that runs cannot be replaced, and it stays whole.
        using (new FileStream(Path.Combine(home, "OmniControl.exe"), FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.Null(AutoStart.Settle(exe, home));
        Assert.Single(Directory.GetFiles(home));
        File.WriteAllText(Path.Combine(from, "OmniControl.dll"), "");
        Assert.False(AutoStart.IsWhole(exe));
    }

    private sealed class Module : IHardwarePlugin
    {
        public int Starts;
        public string Id => "test.module";
        public string Name => "";
        public string Description => "";
        public string Version => "";
        public bool RequiresElevation => false;
        public bool IsSupported => Starts > 0;
        public bool IsEnabled { get; set; } = true;
        public string StatusMessage => "";
        public Task InitializeAsync(CancellationToken cancellationToken = default) { Starts++; return Task.CompletedTask; }
        public void Dispose() { }
    }

    [Fact]
    public async Task Module_ThatWasOffIsStartedWhenItIsSwitchedOn()
    {
        var settings = new SettingsService(); // not loaded, and what is saved here is put back below
        byte[]? file = File.Exists(settings.SettingsFilePath) ? File.ReadAllBytes(settings.SettingsFilePath) : null;
        try
        {
            settings.Current.EnabledPlugins["test.module"] = false;
            using var manager = new PluginManager(settings);
            var module = new Module();
            manager.Register(module);
            await manager.InitializeAllAsync();
            Assert.Equal(0, module.Starts);
            await manager.SetPluginEnabledAsync("test.module", true);
            await manager.SetPluginEnabledAsync("test.module", false);
            await manager.SetPluginEnabledAsync("test.module", true);
            Assert.Equal(1, module.Starts);
        }
        finally
        {
            if (file != null) File.WriteAllBytes(settings.SettingsFilePath, file);
            else File.Delete(settings.SettingsFilePath);
        }
    }

    [Fact]
    public async Task Light_ThatMissedAFrameIsReported()
    {
        var clock = new LampFrameClock(15);
        var told = new TaskCompletionSource();
        int frames = 0;
        using var light = clock.Join(_ => { if (++frames == 3) throw new IOException("asleep"); }, () => { }, keyboard: true, () => told.TrySetResult());
        await told.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(3, frames);
    }
}
