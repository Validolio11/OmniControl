using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using OmniControl.Core.Services;
using OmniControl.Plugins.Peripherals;
using Xunit;

namespace OmniControl.Tests.Reliability;

/// <summary>The order of the sound devices and what is used when some of them are away.</summary>
[Collection("settings folder")]
public sealed class SoundQueueTests
{
    private static AudioEndpointInfo Nova => new() { Id = "nova", Name = "Headphones (SteelSeries Arctis Nova 5X)", IsHeadphones = true };
    private static AudioEndpointInfo Laptop => new() { Id = "laptop", Name = "Speakers (Realtek(R) Audio)" };
    private static AudioEndpointInfo Monitor => new() { Id = "monitor", Name = "M27UA (NVIDIA High Definition Audio)", IsDisplay = true };
    private static AudioEndpointInfo Buds => new() { Id = "buds", Name = "Headphones (Buds)", IsHeadphones = true };

    private readonly List<QueuedSound> _queue = new();
    private string Order => string.Join(' ', _queue.Select(q => q.Id));
    private bool Learn(params AudioEndpointInfo[] present) => SoundQueue.Learn(_queue, present);

    [Fact]
    public void FirstTime_WhatWorksNowLeads_AndMonitorsComeLast()
    {
        Assert.True(Learn(Monitor, Laptop, Nova));
        Assert.Equal("nova laptop monitor", Order);
        _queue.Clear();
        var chosen = Monitor;
        chosen.IsDefault = true;
        Learn(Laptop, Nova, chosen);
        Assert.Equal("monitor nova laptop", Order);
    }

    [Fact]
    public void Headphones_GoAndComeBack_ToTheirPlace()
    {
        Learn(Nova, Laptop, Monitor);
        Assert.Equal("nova", SoundQueue.Choose(_queue, new[] { Monitor, Laptop, Nova }));
        Assert.Equal("laptop", SoundQueue.Choose(_queue, new[] { Monitor, Laptop }));
        Assert.False(Learn(Monitor, Laptop)); // away is not forgotten
        Assert.Equal("nova", SoundQueue.Choose(_queue, new[] { Monitor, Laptop, Nova }));
    }

    [Fact]
    public void TheSecond_IsTheOneTheUserPutThere()
    {
        Learn(Nova, Laptop, Monitor);
        Assert.True(SoundQueue.Move(_queue, "monitor", 1));
        Assert.Equal("nova monitor laptop", Order);
        Assert.Equal("monitor", SoundQueue.Choose(_queue, new[] { Laptop, Monitor }));
    }

    [Theory]
    [InlineData("nova", -1, "nova laptop monitor", false)]
    [InlineData("monitor", 9, "nova laptop monitor", false)]
    [InlineData("nova", 9, "laptop monitor nova", true)]
    [InlineData("monitor", 0, "monitor nova laptop", true)]
    [InlineData("unknown", 0, "nova laptop monitor", false)]
    public void Move_StaysInsideTheQueue(string id, int to, string order, bool isMoved)
    {
        Learn(Nova, Laptop, Monitor);
        Assert.Equal(isMoved, SoundQueue.Move(_queue, id, to));
        Assert.Equal(order, Order);
    }

    [Fact]
    public void NewHeadphones_StandBehindTheChosenOnes_AndAnythingElseAtTheEnd()
    {
        Learn(Nova, Laptop);
        Learn(Laptop, Buds); // the Nova is away and still keeps its place
        Assert.Equal("nova buds laptop", Order);
        Learn(Laptop, Buds, Monitor);
        Assert.Equal("nova buds laptop monitor", Order);
    }

    [Fact]
    public void TheSameDeviceUnderANewNumber_KeepsItsPlace()
    {
        Learn(Nova, Laptop);
        var moved = Nova;
        moved.Id = "nova in another port";
        Assert.True(Learn(Laptop, moved));
        Assert.Equal(new[] { "nova in another port", "laptop" }, _queue.Select(q => q.Id));
    }

    [Fact]
    public void TwoDevicesWithOneName_AreTwoDevices()
    {
        Learn(Nova, Monitor);
        var second = Monitor;
        second.Id = "monitor 2";
        Learn(Nova, Monitor, second);
        Assert.Equal("nova monitor|monitor 2", $"{_queue[0].Id} {string.Join('|', _queue.Skip(1).Select(q => q.Id))}");
    }

    [Fact]
    public void NothingConnected_NothingIsChosen() => Assert.Null(SoundQueue.Choose(_queue, Array.Empty<AudioEndpointInfo>()));

    [Fact]
    public void Queue_IsKeptInTheSettings()
    {
        var settings = new SettingsService();
        settings.Current.SoundOutputs = new() { new("a", "A"), new("b", "B") };
        settings.Save();
        Assert.Equal(new QueuedSound[] { new("a", "A"), new("b", "B") }, new SettingsService().Load().SoundOutputs);
    }

    [Fact]
    public void Window_ShowsWhatIsAwayInItsPlace()
    {
        var settings = new SettingsService();
        settings.Current.SoundOutputs = new() { new("nova", "Nova"), new("laptop", "Laptop"), new("receiver", "Receiver") };
        settings.Current.SoundMicrophones = new() { new("mic", "Mic") };
        var vm = Sandbox.Window(("_settingsService", settings), ("_audioPlugin", new AudioAndEqPlugin()), ("_isHeadsetOff", true));
        vm.AudioItems.Add(new AudioItem(new AudioEndpointInfo { Id = "laptop", Name = "Laptop", IsDefault = true }, vm));
        vm.AudioItems.Add(new AudioItem(new AudioEndpointInfo { Id = "receiver", Name = "Receiver", IsReceiver = true }, vm));
        typeof(MainViewModel).GetMethod("ShowSound", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(vm, null);
        Assert.Equal(new[] { (1, true, false), (2, false, false), (3, true, true) }, vm.Outputs.Select(o => (o.Place, o.IsAway, o.IsHeadsetOff)));
        Assert.Equal((true, false, true), (vm.Outputs[0].IsFirst, vm.Outputs[0].IsHere, vm.Outputs[2].IsLast));
        Assert.True(Assert.Single(vm.Microphones).IsAway);
    }
}
