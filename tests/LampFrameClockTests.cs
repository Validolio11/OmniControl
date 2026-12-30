using System.IO;
using OmniControl.Plugins.Rgb;
using Xunit;

namespace OmniControl.Tests;

public class LampFrameClockTests
{
    [Fact]
    public async Task LateAndReconnectedMouseReceivesTheKeyboardTimestampEvenWithSlowWrites()
    {
        var clock = new LampFrameClock(15);
        double keyboardTime = 0;
        using var keyboard = clock.Join(time =>
        {
            keyboardTime = time;
            Thread.Sleep(6); // multi-report keyboard
        }, () => { }, keyboard: true);
        Assert.True(await keyboard.FirstFrame.WaitAsync(TimeSpan.FromSeconds(3)));

        for (int i = 0; i < 2; i++)
        {
            var paired = new List<(double Keyboard, double Mouse)>();
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var mouse = clock.Join(time =>
            {
                paired.Add((keyboardTime, time));
                if (paired.Count == 4) ready.TrySetResult();
            }, () => { }, keyboard: false);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
            mouse.Dispose();
            Assert.All(paired, pair => Assert.Equal(pair.Keyboard, pair.Mouse));
            Assert.True(paired[^1].Mouse > paired[0].Mouse);
            int stopped = paired.Count;
            mouse.Paint(999);
            Assert.Equal(stopped, paired.Count);
        }
    }

    [Fact]
    public async Task FailureOrRemovalDoesNotStopOtherLampsOrLeaveAnApplyPending()
    {
        var clock = new LampFrameClock(15);
        int closed = 0;
        using var failed = clock.Join(_ => throw new IOException("unplugged"), () => closed++, keyboard: true);
        using var other = clock.Join(_ => { }, () => { }, keyboard: false);
        Assert.False(await failed.FirstFrame.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.True(await other.FirstFrame.WaitAsync(TimeSpan.FromSeconds(3)));
        failed.Dispose();
        Assert.Equal(1, closed);
        other.Dispose();

        using var reconnect = clock.Join(_ => { }, () => { }, keyboard: true);
        Assert.True(await reconnect.FirstFrame.WaitAsync(TimeSpan.FromSeconds(3)));
    }
}
