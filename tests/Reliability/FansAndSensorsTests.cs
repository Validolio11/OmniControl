using System.IO;
using System.Reflection;
using LibreHardwareMonitor.Hardware;
using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using OmniControl.Core.Plugins;
using OmniControl.Core.Services;
using OmniControl.Plugins.Gigabyte;
using OmniControl.Plugins.HardwareGeneric;
using Xunit;

namespace OmniControl.Tests.Reliability;

/// <summary>Fans, profiles and readings on a laptop that exists only in memory.</summary>
public class FansAndSensorsTests
{
    private const int Lowest = GigabyteLaptopPlugin.LowestFixedPercent;
    private static GigabyteLaptopPlugin Plugin(FakeLaptop laptop) => new(laptop, new LaptopLights(null, null));
    public static TheoryData<PerformanceProfile> Profiles => new() { PerformanceProfile.Silent, PerformanceProfile.Balanced, PerformanceProfile.Performance, PerformanceProfile.Turbo };

    // ===== Curves =====

    [Theory, MemberData(nameof(Profiles))]
    public async Task Curve_AWobbleOfTwoDegreesIsNoLeap(PerformanceProfile profile)
    {
        var laptop = new FakeLaptop();
        Assert.True(await Plugin(laptop).SetPerformanceProfileAsync(profile));
        for (int t = 35; t <= 80; t++)
            Assert.True(laptop.At(t + 1) - laptop.At(t - 1) <= 20, $"{profile}: {laptop.At(t - 1):0}% to {laptop.At(t + 1):0}% around {t} degrees");
    }

    [Theory, MemberData(nameof(Profiles))]
    public async Task Curve_MoreHeatNeverMeansLessAirAndHotMeansFull(PerformanceProfile profile)
    {
        var laptop = new FakeLaptop();
        await Plugin(laptop).SetPerformanceProfileAsync(profile);
        for (int t = 1; t < 110; t++) Assert.True(laptop.At(t) >= laptop.At(t - 1));
        Assert.All(new[] { 90, 95, 105, 127, 255 }, t => Assert.Equal(100, laptop.At(t)));
        Assert.True(laptop.At(0) >= Lowest);
    }

    [Theory]
    [InlineData(-50)] [InlineData(0)] [InlineData(5)] [InlineData(20)] [InlineData(100)] [InlineData(255)] [InlineData(int.MaxValue)] [InlineData(int.MinValue)]
    public async Task FixedSpeed_StaysWithinTheScale(int asked)
    {
        var laptop = new FakeLaptop();
        Assert.True(await Plugin(laptop).SetFanModeAsync(FanControlMode.Fixed, asked));
        Assert.InRange(laptop.At(40), Lowest - 0.5, 100);
    }

    public static TheoryData<string, FanCurvePoint[]> UnsafeCurves => new()
    {
        { "zero up to 80, full at 90", new FanCurvePoint[] { new(40, 0), new(55, 0), new(68, 0), new(80, 0), new(90, 100) } },
        { "zero everywhere, ends at 85", new FanCurvePoint[] { new(40, 0), new(55, 0), new(68, 0), new(85, 0) } },
        { "negative and too large", new FanCurvePoint[] { new(-20, -40), new(60, -1), new(82, 900) } },
        { "one point", new FanCurvePoint[] { new(50, 0) } }
    };

    [Theory, MemberData(nameof(UnsafeCurves))]
    public async Task OwnCurve_NeverLeavesAHotLaptopWithoutAir(string name, FanCurvePoint[] points)
    {
        var laptop = new FakeLaptop();
        await Plugin(laptop).ApplyFanCurveAsync(points);
        foreach (int t in new[] { 80, 85, 95 })
            Assert.True(laptop.At(t) >= Lowest && laptop.At(t) <= 100, $"{name}: {laptop.At(t):0}% at {t} degrees");
        Assert.True(laptop.At(95) >= 99, $"{name}: only {laptop.At(95):0}% at 95 degrees");
    }

    // ===== The program is gone =====

    [Fact]
    public async Task Exit_GivesAFixedSpeedBackToTheLaptop()
    {
        var laptop = new FakeLaptop();
        var plugin = Plugin(laptop);
        await plugin.SetFanModeAsync(FanControlMode.Fixed, Lowest);
        plugin.Dispose();
        Assert.False(laptop.IsFixed, "after an ordinary exit the fans stay at a fixed speed that nobody watches");
    }

    [Fact]
    public async Task FixedSpeed_IsRaisedWhenTheProcessorGetsHot()
    {
        var laptop = new FakeLaptop();
        var plugin = Plugin(laptop);
        await plugin.SetFanModeAsync(FanControlMode.Fixed, Lowest);
        laptop.Sensors["getCpuTemp"] = 97;
        for (int i = 0; i < 3; i++) await plugin.PopulateSnapshotAsync(new HardwareSnapshot { IsFull = true });
        Assert.True(laptop.At(97) >= 80, $"the fans stay at {laptop.At(97):0}% with the processor at 97 degrees");
    }

    [Theory, MemberData(nameof(Profiles))]
    public async Task Killed_WithAProfile_TheLaptopGoesOnCoolingByItself(PerformanceProfile profile)
    {
        // taskkill /F runs no code of the program, so what the controller keeps is all there is.
        var laptop = new FakeLaptop();
        await Plugin(laptop).SetPerformanceProfileAsync(profile);
        laptop.DiesAfter = laptop.Commands.Count;
        Assert.Equal(100, laptop.At(95));
        Assert.True(laptop.At(80) > laptop.At(40));
    }

    public static TheoryData<PerformanceProfile, PerformanceProfile> Switches
    {
        get
        {
            var pairs = new TheoryData<PerformanceProfile, PerformanceProfile>();
            foreach (var from in Enum.GetValues<PerformanceProfile>())
                foreach (var to in Enum.GetValues<PerformanceProfile>())
                    if (from != to) pairs.Add(from, to);
            return pairs;
        }
    }

    [Theory, MemberData(nameof(Switches))]
    public async Task Killed_AtAnyMomentOfASwitch_NeverCoolsLessThanBothCurves(PerformanceProfile from, PerformanceProfile to)
    {
        async Task<FakeLaptop> Run(int commands)
        {
            var laptop = new FakeLaptop();
            var plugin = Plugin(laptop);
            await plugin.SetPerformanceProfileAsync(from);
            laptop.DiesAfter = laptop.Commands.Count + commands;
            try { await plugin.SetPerformanceProfileAsync(to); } catch (FakeLaptop.ProcessEnded) { }
            return laptop;
        }
        var (old, now) = (await Run(0), await Run(1000));
        for (int commands = 1; commands < 25; commands++)
        {
            var half = await Run(commands);
            for (int t = 40; t <= 100; t++)
                Assert.True(half.At(t) >= Math.Min(old.At(t), now.At(t)) - 0.5, $"killed after {commands} commands: {half.At(t):0}% at {t}, the curves have {old.At(t):0}% and {now.At(t):0}%");
        }
    }

    [Fact]
    public async Task Refused_ACurveThatIsNotKeptLeavesTheRulesOfTheLaptop()
    {
        var laptop = new FakeLaptop { RefusesTable = true };
        Assert.True(await Plugin(laptop).SetPerformanceProfileAsync(PerformanceProfile.Silent));
        Assert.False(laptop.IsStep || laptop.IsFixed);
        Assert.Equal(100, laptop.At(90));
    }

    [Theory]
    [InlineData("SetFixedFanStatus")] [InlineData("SetStepFanStatus")] [InlineData("SetAutoFanStatus")]
    public async Task PowerLoss_DuringACommand_NeverTakesAwayTheWayBackToAuto(string command)
    {
        // The battery ran out or the power button was held just then. The guard blames the command that was on its way.
        string file = Path.Combine(Sandbox.Folder(), "guard.json");
        var before = new BiosGuard(file, () => DateTime.UtcNow.AddHours(-1));
        before.Before(command);
        var after = new BiosGuard(file, () => DateTime.UtcNow.AddMinutes(1));
        after.Load();
        var laptop = new FakeLaptop(after);
        Assert.True(await Plugin(laptop).SetFanModeAsync(FanControlMode.Auto), $"{command} is blocked for ever, so the program cannot give the fans back");
    }

    [Fact]
    public void PowerLoss_TwiceInARowBlocksUntilTheUserAllowsItAgain()
    {
        string file = Path.Combine(Sandbox.Folder(), "guard.json");
        BiosGuard Next() { var g = new BiosGuard(file, () => DateTime.UtcNow.AddMinutes(1)); g.Load(); return g; }
        var first = Next(); first.Before("SetAutoFanStatus");
        var second = Next();
        Assert.True(second.MaySend("SetAutoFanStatus") && second.Blamed == "SetAutoFanStatus");
        second.Before("SetAutoFanStatus");
        var third = Next();
        Assert.False(third.MaySend("SetAutoFanStatus"));
        third.Forgive();
        Assert.True(Next().MaySend("SetAutoFanStatus"));
        // Any other command is blocked at once, as before.
        third.Before("SetChargeStop");
        Assert.Equal(new[] { "SetChargeStop" }, Next().Blocked);
    }

    [Theory]
    [InlineData(20)] [InlineData(50)] [InlineData(100)]
    public async Task FixedSpeed_IsSteadyWhileTheLaptopIsCoolAndNeverTheFixedModeOfTheController(int percent)
    {
        var laptop = new FakeLaptop();
        await Plugin(laptop).SetFanModeAsync(FanControlMode.Fixed, percent);
        Assert.All(new[] { 0, 30, 50, 65, 70 }, t => Assert.InRange(laptop.At(t), percent - 0.5, percent + 0.5));
        Assert.True(laptop.At(90) == 100 && laptop.IsStep && !laptop.IsFixed);
    }

    // ===== Quick switching =====

    [Fact]
    public async Task Switching_FortyTimesAtOnce_EndsWithTheLastOneWhole()
    {
        var laptop = new FakeLaptop { Yields = true };
        var plugin = Plugin(laptop);
        var order = Enumerable.Range(0, 40).Select(i => (PerformanceProfile)(i % 4)).Append(PerformanceProfile.Balanced).ToArray();
        await Task.WhenAll(order.Select(p => plugin.SetPerformanceProfileAsync(p))).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(FanTable.TableFor(PerformanceProfile.Balanced), laptop.Table);
        Assert.True(laptop.IsStep && !laptop.IsFixed && !laptop.IsMost);
    }

    [Fact]
    public async Task Switching_InTheWindow_CarriesOutOnlyTheLastClick()
    {
        var laptop = new FakeLaptop { Yields = true };
        var plans = new List<Guid>();
        var generic = new GenericHardwarePlugin { ChoosePlan = plan => { plans.Add(plan); return 0; } };
        var settings = new SettingsService();
        using var manager = new PluginManager(settings);
        var plugin = Plugin(laptop);
        await plugin.InitializeAsync();
        manager.Register(plugin);
        var vm = Sandbox.Window(("_settingsService", settings), ("_pluginManager", manager), ("_gigabytePlugin", plugin), ("_genericPlugin", generic));
        var clicks = Enumerable.Range(0, 12).Select(i => (PerformanceProfile)(i % 4)).Append(PerformanceProfile.Performance).Select(vm.SetProfileAsync).ToArray();
        Assert.Equal(PerformanceProfile.Performance, vm.ActiveProfile); // shown at once
        await Task.WhenAll(clicks).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal((PerformanceProfile.Performance, PerformanceProfile.Performance), (vm.ActiveProfile, settings.Current.LastProfile));
        Assert.Equal(FanTable.Fill(FanTable.Game), laptop.Table);
        Assert.InRange(plans.Count, 1, 2); // the first may have begun before the others were clicked
    }

    // ===== Broken readings =====

    [Theory]
    [InlineData(null)] [InlineData(-50)] [InlineData(0)] [InlineData(130)] [InlineData(255)] [InlineData(int.MaxValue)]
    public async Task Laptop_AnImpossibleTemperatureIsNoTemperature(int? raw)
    {
        var laptop = new FakeLaptop();
        (laptop.Sensors["getCpuTemp"], laptop.Sensors["getGpuTemp1"]) = (raw, raw);
        var snapshot = new HardwareSnapshot();
        await Plugin(laptop).PopulateSnapshotAsync(snapshot);
        Assert.Null(snapshot.CpuTempC);
        Assert.Null(snapshot.GpuTempC);
    }

    [Theory]
    [InlineData(-1)] [InlineData(255)] [InlineData(65535)] [InlineData(int.MinValue)]
    public async Task Laptop_AnImpossibleFanStaysOnTheScale(int raw)
    {
        var laptop = new FakeLaptop();
        foreach (var name in new[] { "getRpm1", "getRpm2", "GetCPUFanDuty", "GetGPUFanDuty", "GetBatteryRelativeStateOfCharge" }) laptop.Sensors[name] = raw;
        var snapshot = new HardwareSnapshot { IsFull = true };
        await Plugin(laptop).PopulateSnapshotAsync(snapshot);
        Assert.All(snapshot.Fans, f => Assert.True(f.DutyPercent is >= 0 and <= 100 && f.Rpm >= 0));
        Assert.Null(snapshot.BatteryPercent);
    }

    /// <summary>A sensor of LibreHardwareMonitor with a value chosen by the test.</summary>
    private class Node : DispatchProxy
    {
        public Func<string, object?> Answer = _ => null;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Answer(method!.Name);
        public static T Make<T>(Func<string, object?> answer) where T : class { var proxy = Create<T, Node>(); ((Node)(object)proxy).Answer = answer; return proxy; }
    }

    private static HardwareSnapshot Read(HardwareType type, SensorType kind, string name, float? value)
    {
        var sensor = Node.Make<ISensor>(m => m switch { "get_Value" => value, "get_SensorType" => kind, "get_Name" => name, _ => null });
        var hardware = Node.Make<IHardware>(m => m switch { "get_HardwareType" => type, "get_Sensors" => new[] { sensor }, "get_Name" => "Fake", _ => null });
        var snapshot = new HardwareSnapshot();
        typeof(GenericHardwarePlugin).GetMethod("ProcessHardwareNode", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(new GenericHardwarePlugin(), new object[] { hardware, snapshot });
        return snapshot;
    }

    [Theory]
    [InlineData(float.NaN)] [InlineData(float.PositiveInfinity)] [InlineData(-50f)] [InlineData(0f)] [InlineData(255f)] [InlineData(null)]
    public void Sensor_AnImpossibleProcessorTemperatureIsNoTemperature(float? value) => Assert.Null(Read(HardwareType.Cpu, SensorType.Temperature, "CPU Package", value).CpuTempC);

    [Theory]
    [InlineData(float.NaN)] [InlineData(float.PositiveInfinity)] [InlineData(-50f)] [InlineData(0f)] [InlineData(255f)] [InlineData(null)]
    public void Sensor_AnImpossibleGraphicsTemperatureIsNoTemperature(float? value) => Assert.Null(Read(HardwareType.GpuNvidia, SensorType.Temperature, "GPU Core", value).GpuTempC);

    [Theory]
    [InlineData(float.NaN)] [InlineData(-1f)] [InlineData(255f)] [InlineData(null)]
    public void Sensor_AnImpossibleChargeIsNoCharge(float? value) => Assert.Null(Read(HardwareType.Battery, SensorType.Level, "Charge Level", value).BatteryPercent);

    [Fact]
    public void NoBattery_IsShownAsUnknownAndNotAsEmpty()
    {
        var vm = Sandbox.Window(("_snapshot", new HardwareSnapshot { BatteryPercent = null, IsCharging = true }));
        Assert.Equal(("—", Tone.Calm), (vm.BatteryText, vm.BatteryTone));
    }

    [Theory]
    [InlineData(double.NaN)] [InlineData(double.PositiveInfinity)]
    public void Window_NeverShowsANumberThatIsNone(double value) => Assert.Equal("—", new ThermalView(value, value, value, new double?[] { value }, null).TempText);

    private sealed class Provider(int priority, Func<HardwareSnapshot, Task> read) : ISensorProviderPlugin
    {
        public int Priority => priority;
        public Task PopulateSnapshotAsync(HardwareSnapshot snapshot, CancellationToken cancellationToken = default) => read(snapshot);
        public string Id => $"fake.{priority}"; public string Name => ""; public string Description => ""; public string Version => ""; public string StatusMessage => "";
        public bool RequiresElevation => false; public bool IsSupported => true; public bool IsEnabled { get; set; } = true;
        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }

    private static PluginManager Manager(params Provider[] providers)
    {
        var manager = new PluginManager(new SettingsService());
        foreach (var p in providers) manager.Register(p);
        return manager;
    }

    [Fact]
    public async Task OneSensorThatFails_LeavesTheOthers()
    {
        using var manager = Manager(new Provider(1, _ => throw new InvalidOperationException()), new Provider(2, s => { s.CpuTempC = 61; return Task.CompletedTask; }));
        Assert.Equal(61, (await manager.CollectHardwareSnapshotAsync()).CpuTempC);
    }

    [Fact]
    public async Task OneSensorThatHangs_DoesNotFreezeAllReadings()
    {
        using var manager = Manager(new Provider(1, _ => new TaskCompletionSource().Task), new Provider(2, s => { s.CpuTempC = 61; return Task.CompletedTask; }));
        var reading = manager.CollectHardwareSnapshotAsync();
        Assert.True(await Task.WhenAny(reading, Task.Delay(4000)) == reading, "one silent sensor stops every reading for ever, and the window goes on showing the old numbers");
    }
}
