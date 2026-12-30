using OmniControl.Core.Models;
using OmniControl.Core.Services;
using OmniControl.Plugins.Gigabyte;
using OmniControl.Plugins.HardwareGeneric;
using Xunit;
using static OmniControl.Core.Models.PerformanceProfile;

namespace OmniControl.Tests.Reliability;

/// <summary>The profile that follows what the laptop does.</summary>
[Collection("settings folder")]
public sealed class AutoTests
{
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(4);
    private static readonly Situation Reading = new(5, 1, 50), Office = new(20, 3, 62), Gaming = new(45, 63, 76), Loading = new(40, 2, 66);

    private readonly AutoPilot _pilot = new();
    private PerformanceProfile _now = Balanced;

    /// <summary>Lets time go by; returns every profile that was chosen on the way.</summary>
    private List<PerformanceProfile> Live(Situation seen, int seconds)
    {
        var chosen = new List<PerformanceProfile>();
        for (int t = 0; t < seconds; t += 4)
        {
            var next = _pilot.Follow(_now, seen, Look);
            if (next != _now) chosen.Add(_now = next);
        }
        return chosen;
    }

    [Fact]
    public void AGame_GetsAirWithinSecondsAndKeepsItThroughALoadingScreen()
    {
        Live(Office, 60);
        Assert.Equal(new[] { Performance }, Live(Gaming, 20));
        Assert.Equal(AutoReason.Card, _pilot.Reason);
        Assert.Empty(Live(Loading, 80));
        Assert.Empty(Live(Gaming, 600));
    }

    [Fact]
    public void AfterAGame_ItCalmsDownStepByStep()
    {
        Live(Gaming, 60);
        Assert.Empty(Live(Reading, 100));
        Assert.Equal(AutoReason.Waiting, _pilot.Reason);
        Assert.Equal(new[] { Balanced, Silent }, Live(Reading, 400));
        Assert.Equal(AutoReason.Calm, _pilot.Reason);
    }

    [Fact]
    public void OpeningAProgram_ChangesNothing()
    {
        Live(Office, 60);
        for (int i = 0; i < 10; i++)
        {
            Assert.Empty(Live(new(95, 25, 84), 4));
            Assert.Empty(Live(Office, 40));
        }
    }

    /// <summary>As measured: a processor alone stands at 95 degrees for up to 14 seconds and then at 72 to 76. The user finds more air for that too loud.</summary>
    [Fact]
    public void AProcessorAtFullWork_StaysWithTheBalance()
    {
        Live(Office, 60);
        Assert.Empty(Live(new(100, 1, 95), 16));
        Assert.Empty(Live(new(100, 1, 76), 1200));
    }

    [Fact]
    public void LastingHeat_GetsMoreAir_AndEverythingOnlyWhenThatIsNotEnough()
    {
        Live(Office, 60);
        Assert.Equal(new[] { Performance }, Live(new(100, 1, 90), 60));
        Assert.Equal(AutoReason.Heat, _pilot.Reason);
        Assert.Equal(new[] { Turbo }, Live(new(100, 1, 90), 120));
        Assert.Empty(Live(new(100, 1, 80), 600)); // that is what the full air holds it at
        Assert.Equal(new[] { Performance }, Live(new(100, 1, 74), 240));
    }

    [Theory]
    [InlineData(11, 13)] [InlineData(22, 27)]
    public void WorkAroundOneNumber_DoesNotSwing(double low, double high)
    {
        int changes = 0;
        for (int i = 0; i < 200; i++) changes += Live(new(i % 2 == 0 ? low : high, i % 2 == 0 ? 11 : 31, 63), 60).Count;
        Assert.InRange(changes, 0, 3);
    }

    [Fact]
    public void WithoutAnyReading_NothingChanges() => Assert.Empty(Live(default, 1200));

    [Fact]
    public void ARefusal_IsNotRepeatedForAMinute()
    {
        _pilot.Rest();
        Assert.Empty(Live(Gaming, 56));
        Assert.Equal(new[] { Performance }, Live(Gaming, 12));
    }

    // ===== In the window =====

    private static async Task<(MainViewModelParts Parts, FakeLaptop Laptop)> WindowAsync(bool refuses = false)
    {
        var laptop = new FakeLaptop { Yields = true, RefusesTable = refuses };
        var settings = new SettingsService();
        var manager = new PluginManager(settings);
        var plugin = new GigabyteLaptopPlugin(laptop, new LaptopLights(null, null));
        await plugin.InitializeAsync();
        manager.Register(plugin);
        var generic = new GenericHardwarePlugin { ChoosePlan = _ => refuses ? 1u : 0 };
        var vm = Sandbox.Window(("_settingsService", settings), ("_pluginManager", manager), ("_gigabytePlugin", plugin), ("_genericPlugin", generic), ("_pilot", new AutoPilot()));
        Sandbox.Set(vm, "_fanDraft", null);
        return (new(vm, settings), laptop);
    }
    private sealed record MainViewModelParts(OmniControl.App.ViewModels.MainViewModel Window, SettingsService Settings);

    [Fact]
    public async Task Window_AutoFollowsAGame_AndAClickEndsIt()
    {
        var (parts, laptop) = await WindowAsync();
        var vm = parts.Window;
        await vm.SetAutoAsync();
        Assert.Equal(("Auto", "Auto", Balanced, true), (vm.FanView, vm.ProfileView, vm.ActiveProfile, parts.Settings.Current.IsProfileAuto));
        for (int i = 0; i < 5; i++) await vm.FollowSituationAsync(Gaming, Look);
        Assert.Equal((Performance, "Auto"), (vm.ActiveProfile, vm.FanView));
        Assert.Equal(FanTable.TableFor(Performance), laptop.Table);
        Assert.Contains("працює відеокарта", vm.AutoText);

        await vm.SetProfileAsync(Silent);
        for (int i = 0; i < 20; i++) await vm.FollowSituationAsync(Gaming, Look);
        Assert.Equal((Silent, "Silent", false), (vm.ActiveProfile, vm.FanView, new SettingsService().Load().IsProfileAuto));
        Assert.Equal(FanTable.TableFor(Silent), laptop.Table);
    }

    [Fact]
    public async Task Window_AClickInTheMiddleOfAChange_HasTheLastWord()
    {
        var (parts, laptop) = await WindowAsync();
        var vm = parts.Window;
        await vm.SetAutoAsync();
        var change = vm.FollowSituationAsync(Gaming, Look);
        var click = vm.SetProfileAsync(Silent);
        await Task.WhenAll(change, click).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal((Silent, false), (vm.ActiveProfile, vm.IsAuto));
        Assert.Equal(FanTable.TableFor(Silent), laptop.Table);
    }

    [Fact]
    public async Task Window_OnTheBattery_TheQuietProfileStays()
    {
        var (parts, laptop) = await WindowAsync();
        var vm = parts.Window;
        Sandbox.Set(vm, "IsSaving", true);
        await vm.SetAutoAsync();
        for (int i = 0; i < 20; i++) await vm.FollowSituationAsync(Gaming, Look);
        Assert.Equal((Silent, Balanced), (vm.ActiveProfile, parts.Settings.Current.ProfileBeforeBattery));
        Assert.Equal(FanTable.TableFor(Silent), laptop.Table);
    }

    [Fact]
    public async Task Window_ASteadySpeed_EndsAuto()
    {
        var (parts, _) = await WindowAsync();
        await parts.Window.SetAutoAsync();
        await parts.Window.SetFanModeAsync(FanControlMode.Fixed);
        Assert.Equal((false, false, "Fixed"), (parts.Window.IsAuto, parts.Settings.Current.IsProfileAuto, parts.Window.FanView));
    }

    [Fact]
    public async Task Window_WhenNothingIsAccepted_AutoIsNotShownAsOn()
    {
        var (parts, _) = await WindowAsync(refuses: true);
        await parts.Window.SetAutoAsync();
        bool isOn = parts.Window.IsAuto;
        Assert.Equal(parts.Settings.Current.IsProfileAuto, isOn);
    }

    [Fact]
    public async Task Laptop_TheTwoTemperatures_AreReadAlone()
    {
        var laptop = new FakeLaptop();
        var plugin = new GigabyteLaptopPlugin(laptop, new LaptopLights(null, null));
        await plugin.InitializeAsync();
        Assert.Equal((55d, 45d), await plugin.ReadHeatAsync());
        laptop.Sensors["getCpuTemp"] = 255;
        Assert.Equal((null, 45d), await plugin.ReadHeatAsync());
        Assert.Empty(laptop.Commands);
    }

    [Fact]
    public void Work_OfThisComputer_IsAShare()
    {
        var meter = new WorkMeter();
        meter.Read();
        Thread.Sleep(300);
        var (processor, card) = meter.Read();
        Assert.InRange(processor!.Value, 0, 100);
        Assert.InRange(card ?? 0, 0, 100);
    }
}
