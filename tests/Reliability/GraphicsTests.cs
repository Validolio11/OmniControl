using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using OmniControl.Core.Services;
using OmniControl.Plugins.Gigabyte;
using OmniControl.Plugins.HardwareGeneric;
using Xunit;

namespace OmniControl.Tests.Reliability;

[Collection("Graphics")]
public sealed class GraphicsTests
{
    private sealed class FakeCard : INvidiaCard
    {
        public bool IsPresent { get; set; } = true;
        public bool? HoldsScreen { get; set; } = false;
        public IReadOnlyList<string>? Users { get; set; } = Array.Empty<string>();
        public bool IsHelperOn { get; private set; } = true;
        public int Restarts { get; private set; }
        public Task<IReadOnlyList<string>?> UsersAsync() => Task.FromResult(Users);
        public Task SetHelperAsync(bool on) { IsHelperOn = on; return Task.CompletedTask; }
        public Task FindDevicesAsync() => Task.CompletedTask;
        public bool Restart() { Restarts++; return true; }
    }

    private sealed class FakePanel : ILaptopPanel
    {
        public int? Hertz { get; set; } = 165;
        public bool? IsOnNvidia { get; set; } = false;
        public bool Set(int hertz) { Hertz = hertz; return true; }
    }
    private readonly FakePanel _panel = new();

    private async Task<(MainViewModel Vm, FakeLaptop Laptop, FakeCard Card, SettingsService Settings)> StartAsync(int? bios, Action<FakeLaptop, FakeCard>? change = null)
    {
        (MainViewModel.BeforeRestart, MainViewModel.CardStep) = (TimeSpan.Zero, TimeSpan.Zero);
        var card = new FakeCard();
        var laptop = new FakeLaptop { CardPower = on => card.IsPresent = on };
        laptop.Sensors["GetPEG2orSG2"] = bios;
        change?.Invoke(laptop, card);
        var plugin = new GigabyteLaptopPlugin(laptop, new LaptopLights()) { HasCard = () => card.IsPresent };
        var settings = new SettingsService();
        (settings.Current.IsCardOff, settings.Current.IsCardOffWanted, settings.Current.IsCardOffForBattery, settings.Current.SaveOnBattery, settings.Current.HertzBefore) = (false, false, false, true, null);
        var manager = new PluginManager(settings);
        await plugin.InitializeAsync();
        manager.Register(plugin);
        var vm = Sandbox.Window(("_settingsService", settings), ("_pluginManager", manager), ("_gigabytePlugin", plugin), ("_genericPlugin", new GenericHardwarePlugin()), ("_card", card), ("_panel", _panel));
        var snapshot = new HardwareSnapshot { IsFull = true };
        await plugin.PopulateSnapshotAsync(snapshot);
        vm.Snapshot = snapshot;
        return (vm, laptop, card, settings);
    }

    private static Task PickAsync(MainViewModel vm, GraphicsMode mode)
    {
        Sandbox.Set(vm, "_graphicsDraft", mode);
        return vm.SwitchGraphicsAsync();
    }

    [Theory]
    [InlineData(null, true, null)] // another laptop: no switch is shown
    [InlineData(1, true, GraphicsMode.Nvidia)]
    [InlineData(0, true, GraphicsMode.Balanced)]
    [InlineData(2, true, GraphicsMode.Balanced)]
    [InlineData(0, false, GraphicsMode.Saving)]
    public async Task Mode_IsReadAsGigabyteReadsIt(int? bios, bool hasCard, GraphicsMode? mode)
    {
        var (vm, _, _, _) = await StartAsync(bios, (_, card) => card.IsPresent = hasCard);
        Assert.Equal(mode, vm.Snapshot.Graphics);
        Assert.Equal((mode != null, mode == null ? 4 : 3), (vm.HasGraphics, vm.HomeLevels));
    }

    [Theory]
    [InlineData(1, GraphicsMode.Balanced, 0)]
    [InlineData(0, GraphicsMode.Nvidia, 1)]
    public async Task Panel_MovesWithOneCommandAndARestart(int bios, GraphicsMode to, int sent)
    {
        var (vm, laptop, card, _) = await StartAsync(bios);
        await PickAsync(vm, to);
        Assert.Equal(sent, laptop.Sensors["GetPEG2orSG2"]);
        Assert.Equal(new[] { "SetPEG2orSG2" }, laptop.Commands);
        Assert.Equal(1, card.Restarts);
    }

    [Fact]
    public async Task ChoosingAlone_ChangesNothing()
    {
        var (vm, laptop, card, _) = await StartAsync(1);
        Sandbox.Set(vm, "_graphicsDraft", GraphicsMode.Balanced);
        Assert.True(vm.IsGraphicsWaiting);
        Assert.Equal("Перезапустити", vm.GraphicsAction);
        Assert.Empty(laptop.Commands);
        Assert.Equal(0, card.Restarts);
    }

    [Fact]
    public async Task Saving_FromBalanceAndBack_NeedsNoRestart()
    {
        var (vm, laptop, card, settings) = await StartAsync(0);
        await PickAsync(vm, GraphicsMode.Saving);
        Assert.False(card.IsPresent || card.IsHelperOn);
        Assert.True(settings.Current.IsCardOff);
        vm.Snapshot = new HardwareSnapshot { Graphics = GraphicsMode.Saving };
        await PickAsync(vm, GraphicsMode.Balanced);
        Assert.True(card.IsPresent && card.IsHelperOn);
        Assert.False(settings.Current.IsCardOff);
        Assert.Equal(new[] { "SetNvPowerConfig", "SetNvPowerConfig" }, laptop.Commands);
        Assert.Equal(0, card.Restarts);
    }

    public static TheoryData<int, bool?, string[]?> Unsafe => new()
    {
        { 0, true, Array.Empty<string>() },         // a monitor on HDMI
        { 0, null, Array.Empty<string>() },         // nobody knows where the picture comes from
        { 0, false, new[] { "AfterFX", "chrome" } },
        { 0, false, null }                          // nobody knows who uses the card
    };

    [Theory, MemberData(nameof(Unsafe))]
    public async Task Saving_NeverTakesThePowerFromACardInUse(int bios, bool? holdsScreen, string[]? users)
    {
        var (vm, laptop, card, settings) = await StartAsync(bios, (_, c) => (c.HoldsScreen, c.Users) = (holdsScreen, users));
        await PickAsync(vm, GraphicsMode.Saving);
        Assert.Empty(laptop.Commands);
        Assert.True(card.IsPresent && card.IsHelperOn);
        Assert.False(settings.Current.IsCardOff);
    }

    [Fact]
    public async Task Saving_FromNvidia_TakesThePowerOnlyAfterTheRestart()
    {
        var (vm, laptop, card, settings) = await StartAsync(1);
        await PickAsync(vm, GraphicsMode.Saving);
        Assert.Equal(new[] { "SetPEG2orSG2" }, laptop.Commands);
        Assert.True(card.IsPresent && settings.Current.IsCardOffWanted);
        Assert.Equal(1, card.Restarts);
        await vm.FinishBatteryModeAsync(); // the next start, with the panel on Intel
        Assert.False(card.IsPresent || settings.Current.IsCardOffWanted);
        Assert.Equal(1, card.Restarts);
    }

    [Fact]
    public async Task Saving_AfterARestartThatChangedNothing_LeavesThePower()
    {
        var (vm, laptop, card, settings) = await StartAsync(1);
        settings.Current.IsCardOffWanted = true;
        await vm.FinishBatteryModeAsync();
        Assert.Empty(laptop.Commands);
        Assert.True(card.IsPresent);
        Assert.False(settings.Current.IsCardOffWanted);
    }

    [Fact]
    public async Task Saving_LooksAtTheLaptopAndNotAtAnOldReading()
    {
        var (vm, laptop, card, _) = await StartAsync(1);
        vm.Snapshot = new HardwareSnapshot { Graphics = GraphicsMode.Balanced };
        await PickAsync(vm, GraphicsMode.Saving);
        Assert.DoesNotContain("SetNvPowerConfig", laptop.Commands);
        Assert.True(card.IsPresent);
    }

    [Theory]
    [InlineData(1, true, true, "Перезапустити")]
    [InlineData(0, true, true, "Перейти")]
    [InlineData(0, false, true, null)]  // already without NVIDIA
    [InlineData(null, true, true, null)]
    [InlineData(0, true, false, null)]  // saving is switched off by the user
    public async Task Charger_Unplugged_OnlyAsks(int? bios, bool hasCard, bool saves, string? action)
    {
        var (vm, laptop, card, settings) = await StartAsync(bios, (_, c) => c.IsPresent = hasCard);
        settings.Current.SaveOnBattery = saves;
        var asked = new List<bool>();
        vm.BatteryQuestion += asked.Add;
        await vm.AskAboutBatteryAsync();
        Assert.Equal(action != null, asked.Contains(true));
        if (action != null) Assert.Equal(action, vm.BatteryAction);
        Assert.Empty(laptop.Commands);
        Assert.Equal(0, card.Restarts);
    }

    [Fact]
    public async Task Charger_AsksOncePerPlugAndNotPerPercent()
    {
        var (vm, _, _, _) = await StartAsync(0);
        int asked = 0;
        vm.BatteryQuestion += ask => { if (ask) asked++; };
        await vm.FollowGraphicsAsync(onBattery: false);
        for (int percent = 0; percent < 5; percent++) await vm.FollowGraphicsAsync(onBattery: true);
        Assert.Equal(1, asked);
        await vm.FollowGraphicsAsync(onBattery: false);
        await vm.FollowGraphicsAsync(onBattery: true);
        Assert.Equal(2, asked);
    }

    [Fact]
    public async Task Card_WithoutPower_HasNoTemperature()
    {
        var (vm, _, _, _) = await StartAsync(0, (_, c) => c.IsPresent = false);
        Assert.Null(vm.Snapshot.GpuTempC);
        Assert.Equal(45, (await StartAsync(0)).Vm.Snapshot.GpuTempC);
    }

    [Fact]
    public async Task Charger_UnpluggedWithAMonitorOnHdmi_SaysWhatIsInTheWay()
    {
        var (vm, laptop, card, settings) = await StartAsync(0, (_, c) => c.HoldsScreen = true);
        var told = new List<string>();
        vm.Notice += (_, text, _) => told.Add(text);
        await vm.AskAboutBatteryAsync();
        Assert.Contains("HDMI", vm.BatteryAsk);
        await vm.AcceptBatteryAsync(); // the cable is still there
        Assert.Contains("HDMI", Assert.Single(told));
        Assert.Empty(laptop.Commands);
        Assert.True(card.IsPresent && !settings.Current.IsCardOff);
        card.HoldsScreen = false;
        await vm.AskAboutBatteryAsync();
        Assert.DoesNotContain("HDMI", vm.BatteryAsk);
        await vm.AcceptBatteryAsync();
        Assert.False(card.IsPresent);
    }

    [Fact]
    public async Task Charger_Back_ReturnsWhatWentWithIt()
    {
        var (vm, _, card, settings) = await StartAsync(0);
        await vm.AcceptBatteryAsync();
        Assert.False(card.IsPresent);
        await vm.ChargerIsBackAsync();
        Assert.True(card.IsPresent && card.IsHelperOn);
        Assert.False(settings.Current.IsCardOffForBattery);
    }

    [Fact]
    public async Task Charger_Back_LeavesTheModeTheUserChose()
    {
        var (vm, _, card, _) = await StartAsync(0);
        await PickAsync(vm, GraphicsMode.Saving);
        await vm.ChargerIsBackAsync();
        Assert.False(card.IsPresent);
    }

    [Fact]
    public async Task Panel_IsCalmOnlyWithoutNvidiaAndWithoutTheCharger()
    {
        var (vm, _, card, settings) = await StartAsync(0);
        await vm.FollowHertzAsync(onBattery: true);
        Assert.Equal(165, _panel.Hertz); // balance
        card.IsPresent = false;
        await vm.FollowHertzAsync(onBattery: false);
        Assert.Equal(165, _panel.Hertz);
        await vm.FollowHertzAsync(onBattery: true);
        Assert.Equal((60, 165), (_panel.Hertz, settings.Current.HertzBefore));
        await vm.FollowHertzAsync(onBattery: true); // a second look forgets nothing
        Assert.Equal(165, settings.Current.HertzBefore);
        await vm.FollowHertzAsync(onBattery: false);
        Assert.Equal((165, null), (_panel.Hertz, settings.Current.HertzBefore));
    }

    [Theory]
    [InlineData(true)] [InlineData(null)]
    public async Task Panel_OnNvidiaOrUnknown_IsNeverCalm(bool? isOnNvidia)
    {
        var (vm, _, _, _) = await StartAsync(0, (_, c) => c.IsPresent = false);
        _panel.IsOnNvidia = isOnNvidia;
        await vm.FollowHertzAsync(onBattery: true);
        Assert.Equal(165, _panel.Hertz);
    }

    [Fact]
    public async Task Panel_ARateOfTheUserStays()
    {
        var (vm, _, _, _) = await StartAsync(0, (_, c) => c.IsPresent = false);
        await vm.FollowHertzAsync(onBattery: true);
        _panel.Hertz = 48;
        await vm.FollowHertzAsync(onBattery: false);
        Assert.Equal(48, _panel.Hertz);
    }

    [Fact]
    public async Task Saving_ThatTheLaptopIgnores_PutsEverythingBack()
    {
        var (vm, _, card, settings) = await StartAsync(0, (laptop, _) => laptop.CardPower = null);
        await PickAsync(vm, GraphicsMode.Saving);
        Assert.True(card.IsPresent && card.IsHelperOn);
        Assert.False(settings.Current.IsCardOff);
    }

    [Fact]
    public async Task Nvidia_FromSaving_GetsItsPowerBeforeThePicture()
    {
        var (vm, laptop, card, _) = await StartAsync(0, (_, c) => c.IsPresent = false);
        await PickAsync(vm, GraphicsMode.Nvidia);
        Assert.Equal(new[] { "SetNvPowerConfig", "SetPEG2orSG2" }, laptop.Commands);
        Assert.True(card.IsPresent);
        Assert.Equal(1, card.Restarts);
    }

    [Fact]
    public async Task Nvidia_ThatGetsNoPower_IsNotGivenThePicture()
    {
        var (vm, laptop, card, _) = await StartAsync(0, (l, c) => (l.CardPower, c.IsPresent) = (null, false));
        await PickAsync(vm, GraphicsMode.Nvidia);
        Assert.DoesNotContain("SetPEG2orSG2", laptop.Commands);
        Assert.Equal(0, card.Restarts);
    }

    [Fact]
    public async Task Start_AfterSaving_TurnsTheHelperOnAgain()
    {
        var (vm, _, card, settings) = await StartAsync(0);
        settings.Current.IsCardOff = true;
        await card.SetHelperAsync(false);
        await vm.RestoreCardAsync();
        Assert.True(card.IsHelperOn);
        Assert.False(settings.Current.IsCardOff);
    }

    [Fact]
    public void Users_AreNamedOnceAndWithoutTheirFolders()
        => Assert.Equal(new[] { "AfterFX", "chrome", "невідома програма" }, NvidiaCard.Names("[Insufficient Permissions]\r\n" + "C:\\Program Files\\Google\\chrome.exe\r\nC:\\Adobe\\AfterFX.exe\r\nC:\\Google\\Chrome.exe\r\n\r\n"));
}
