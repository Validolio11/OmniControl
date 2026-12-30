using System.Buffers.Binary;
using OmniControl.Core.Models;
using OmniControl.Plugins.Rgb;
using Xunit;

namespace OmniControl.Tests;

public class KeyboardLampsTests
{
    private const int Count = 82;

    private static void Reply(byte[] data, int id)
    {
        Assert.Equal(3, data[0]);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(1), (ushort)id);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(3), (uint)(id % 14 * 19200 + 12490));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(7), (uint)(id / 14 * 18000 + 5730));
        data.AsSpan(23, 4).Fill(255);
        data[27] = 1;
    }

    [Fact]
    public void FalchionFrame_AddressesEveryLampOnceAndCommitsOnlyAtTheEnd()
    {
        // A read may start in the middle of the receiver's auto-incrementing list.
        int next = 17;
        var lights = KeyboardLamps.Read(Count, 305790, 110190, report => Reply(report, next++ % Count));
        Assert.NotNull(lights);
        Assert.Equal(12490d / 305790, lights.Points[0].X);
        Assert.Equal(12.490 - 305.790 / 2, lights.Places[0].X, 6);
        Assert.Equal(new KeyboardSize(305.790, 110.190), lights.Size);
        foreach (var mode in Enum.GetValues<RgbEffectMode>().Where(LightingPattern.IsSoftware))
        {
            var brush = new LightBrush(new LightState("#9005FF", 75, mode));
            var reports = lights.Render(brush, 3.7);
            Assert.Equal(11, reports.Length);
            int id = 0;
            for (int i = 0; i < reports.Length; i++)
            {
                var packet = reports[i];
                Assert.Equal(51, packet.Length);
                Assert.Equal(4, packet[0]);
                Assert.Equal(i == 10 ? 2 : 8, packet[1]);
                Assert.Equal(i == 10 ? 1 : 0, packet[2]);
                for (int slot = 0; slot < 8; slot++)
                {
                    int lamp = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(3 + slot * 2));
                    var bytes = packet.AsSpan(19 + slot * 4, 4);
                    if (slot >= packet[1])
                    {
                        Assert.Equal(0, lamp);
                        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
                        continue;
                    }
                    Assert.Equal(id, lamp);
                    var p = lights.Places[id++];
                    var expected = brush.At(3.7, p.X, p.Y).ForLamps();
                    Assert.Equal(expected, new RgbColor(bytes[0], bytes[1], bytes[2]));
                    Assert.Equal(255, bytes[3]);
                }
            }
            Assert.Equal(Count, id);
        }
    }

    [Fact]
    public void MouseMatchesTheActualMiddleKeyForEveryEffectAndSpeed()
    {
        int id = 0;
        var keyboard = KeyboardLamps.Read(Count, 305790, 110190, report => Reply(report, id++))!;
        int middle = Array.IndexOf(keyboard.Places.ToArray(), keyboard.Center);
        Assert.InRange(middle, 0, Count - 1);
        var modes = Enum.GetValues<RgbEffectMode>().Where(LightingPattern.IsAnimated);
        foreach (var mode in modes)
        foreach (int speed in new[] { 25, 100, 155, 200 })
        {
            var state = new LightState("#7341FF", 75, mode) { Speed = default(LightSpeed).ChangeTo(speed, 23.7) };
            var keys = new LampFrames(state, keyboard, keyboard.Center, 5, 51, Count);
            var mouse = new LampFrames(state, null, keyboard.Center, 5, 51, 1);
            for (int frame = 0; frame < 32; frame++)
            {
                double now = 25 + frame * 0.083;
                var reports = keys.Render(now);
                var key = reports.Length == 1 ? reports[0].AsSpan(6, 4) :
                    reports[middle / 8].AsSpan(19 + middle % 8 * 4, 4);
                Assert.True(key.SequenceEqual(mouse.Render(now)[0].AsSpan(6, 4)), $"{mode} at {speed}%");
            }
        }
    }

    [Fact]
    public void BadOrIncompleteLayout_LeavesWholeDeviceLightingAvailable()
    {
        Assert.Null(KeyboardLamps.Read(Count, 305790, 110190, report => Reply(report, 0)));
        Assert.Null(KeyboardLamps.Read(Count, 305790, 110190, report => Reply(report, Count)));
        Assert.Null(KeyboardLamps.Read(Count, 305790, 110190, report => { Reply(report, 0); report[27] = 0; }));
        Assert.Null(KeyboardLamps.Read(Count, 305790, 110190, report => { Reply(report, 0); report[24] = 0; }));
        Assert.Null(KeyboardLamps.Read(Count, 12000, 110190, report => Reply(report, 0)));
    }
}
