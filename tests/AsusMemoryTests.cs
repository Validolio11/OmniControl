using OmniControl.App.ViewModels;
using OmniControl.Plugins.Peripherals;
using Xunit;

namespace OmniControl.Tests;

/// <summary>Devices that answer like the recorded ones and keep what is written to the active profile.</summary>
public class AsusMemoryTests
{
    public AsusMemoryTests() => AsusMemory.PauseMs = 0;

    private sealed class Mouse
    {
        public int Active = 2;
        public readonly byte[][] Dpi = Enumerable.Range(0, 5).Select(n => Enumerable.Range(0, 4).SelectMany(s => new byte[] { (byte)(7 + n + s), 0, (byte)(7 + n + s), 0 }).ToArray()).ToArray();
        public readonly byte[] Rate = { 3, 3, 6, 3, 1 }, Snapping = { 0, 1, 1, 0, 0 }, Sleep = { 2, 2, 0xFF, 2, 2 }, Low = { 20, 20, 30, 20, 0 };
        public int Writes, SilentFor = -1;
        public byte[]? Talk(params byte[] c)
        {
            var reply = new byte[63];
            c.CopyTo(reply, 0);
            switch (c[0], c[1])
            {
                case (0x12, 0x00): (reply[10], reply[11]) = ((byte)Active, 3); break;
                case (0x12, 0x04) when c.Length > 2: Dpi[Active].CopyTo(reply, 4); break;
                case (0x12, 0x04): (reply[12], reply[16]) = ((byte)(Rate[Active] << 4 | 3), Snapping[Active]); break;
                case (0x12, 0x07): (reply[4], reply[5], reply[6]) = (74, Sleep[Active], Low[Active]); break;
                case (0x50, 0x02): Active = c[2]; break;
                case (0x50, 0x03): break;
                case (0x51, 0x31):
                    if (Active == SilentFor) return null;
                    Writes++;
                    if (c[2] < 4) c[4..8].CopyTo(Dpi[Active], c[2] * 4); else if (c[2] == 4) Rate[Active] = c[4]; else Snapping[Active] = c[4];
                    break;
                case (0x51, 0x37): Writes++; (Sleep[Active], Low[Active]) = (c[4], c[6]); break;
                default: throw new InvalidOperationException(Convert.ToHexString(c));
            }
            return reply;
        }
        public string All => string.Join("|", Enumerable.Range(0, 5).Select(n => $"{Convert.ToHexString(Dpi[n])},{Rate[n]},{Snapping[n]},{Sleep[n]},{Low[n]}"));
    }

    [Fact]
    public void MouseProfileGoesIntoAllOthersAndBack()
    {
        var mouse = new Mouse();
        string before = mouse.All;
        var copy = AsusMemory.CopyMouse(mouse.Talk);
        Assert.True(copy.IsDone);
        Assert.Equal(2, mouse.Active);
        Assert.Equal(new[] { 0, 1, 3, 4 }, copy.Before.Keys.Order());
        Assert.Single(mouse.All.Split('|').Distinct());
        Assert.All(mouse.Sleep, s => Assert.Equal(0xFF, s));
        // Nothing is written twice into the memory.
        int writes = mouse.Writes;
        Assert.True(AsusMemory.CopyMouse(mouse.Talk).IsDone);
        Assert.Equal(writes, mouse.Writes);
        Assert.True(AsusMemory.RestoreMouse(mouse.Talk, copy.Before));
        Assert.Equal((before, 2), (mouse.All, mouse.Active));
    }

    [Fact]
    public void MouseThatStopsAnsweringKeepsItsProfiles()
    {
        var mouse = new Mouse { SilentFor = 3 };
        string before = mouse.All;
        Assert.False(AsusMemory.CopyMouse(mouse.Talk).IsDone);
        Assert.Equal((before, 2), (mouse.All, mouse.Active));
        Assert.False(AsusMemory.PickMouse(mouse.Talk, 5));
        Assert.False(AsusMemory.CopyMouse(_ => null).IsDone);
    }

    private sealed class Keyboard
    {
        public int Active = 1; // 0 is the ordinary one
        public readonly byte[] Sleep = { 2, 0xFF, 2, 2, 3, 2 };
        /// <summary>The real keyboard forgets a time that was not stored before another profile is chosen.</summary>
        public byte? Tried = null;
        public readonly Dictionary<int, int>[] Keys = Enumerable.Range(0, 6).Select(_ => new Dictionary<int, int>()).ToArray();
        public int RefusesIn = -1;
        public byte[]? Talk(params byte[] c)
        {
            var reply = new byte[63];
            c.CopyTo(reply, 0);
            switch (c[0], c[1])
            {
                case (0x12, 0x00): reply[10] = (byte)(Active == 0 ? 6 : Active); break;
                case (0x12, 0x01): (reply[5], reply[6], reply[10]) = (65, Tried ?? Sleep[Active], 65); break;
                case (0x51, 0x00): (Active, Tried) = (c[4], null); break;
                case (0x51, 0x20):
                    if (Active == RefusesIn && c[2] == 0x4C) return null;
                    int action = c[4] | c[5] << 8;
                    if (action == c[2]) Keys[Active].Remove(c[2]); else Keys[Active][c[2]] = action;
                    break;
                case (0x51, 0x38): Tried = c[4]; break;
                case (0x50, 0x55): Sleep[Active] = Tried ?? Sleep[Active]; break;
                default: throw new InvalidOperationException(Convert.ToHexString(c));
            }
            return reply;
        }
        public string All => string.Join("|", Enumerable.Range(0, 6).Select(n => $"{Sleep[n]}:{string.Join(",", Keys[n].OrderBy(k => k.Key))}"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    public void KeyboardProfileGoesIntoAllOthersOrNothingChanges(int refusesIn)
    {
        var keyboard = new Keyboard { RefusesIn = refusesIn };
        keyboard.Keys[1][0x4B] = 0xBB; keyboard.Keys[1][0x4C] = 0x1F0;
        keyboard.Keys[2][0x4B] = 0xBB; keyboard.Keys[3][0x3A] = 0x3B;
        string before = keyboard.All;
        var known = Enumerable.Range(1, 6).ToDictionary(n => n, n => (IReadOnlyDictionary<int, int>)new Dictionary<int, int>(keyboard.Keys[n % 6]));
        var copy = AsusMemory.CopyKeyboard(keyboard.Talk, n => known[n]);
        Assert.Equal(1, keyboard.Active);
        Assert.Equal(refusesIn < 0, copy.IsDone);
        if (!copy.IsDone) { Assert.Equal(before, keyboard.All); return; }
        Assert.Single(keyboard.All.Split('|').Distinct());
        Assert.True(AsusMemory.RestoreKeyboard(keyboard.Talk, _ => known[1], copy.Before));
        Assert.Equal((before, 1), (keyboard.All, keyboard.Active));
    }

    [Fact]
    public void TimeThatWasOnlyTriedIsStoredBeforeTheProfileIsLeft()
    {
        var keyboard = new Keyboard { Tried = 4 };
        Assert.True(AsusMemory.CopyKeyboard(keyboard.Talk, _ => new Dictionary<int, int>()).IsDone);
        Assert.All(keyboard.Sleep, s => Assert.Equal(4, s));
    }

    [Fact]
    public void OrdinaryProfileOfTheKeyboardIsTheSixth()
    {
        var keyboard = new Keyboard();
        Assert.True(AsusMemory.PickKeyboard(keyboard.Talk, 6));
        Assert.Equal((0, 6), (keyboard.Active, AsusMemory.KeyboardActive(keyboard.Talk)));
        Assert.False(AsusMemory.PickKeyboard(keyboard.Talk, 0));
        Assert.False(AsusMemory.PickKeyboard(keyboard.Talk, 7));
    }

    [Fact]
    public async Task WritingOverProfilesIsAskedTwiceAndCanBeTakenBack()
    {
        int copies = 0, restores = 0;
        var profiles = new DeviceProfiles(new[] { new ProfileChoice(0, "1", "1") }, "silent", "", _ => false, () => { copies++; return true; }, () => { restores++; return true; }, _ => { }, () => Task.CompletedTask) { Active = 0 };
        async Task Until(string text) { for (int i = 0; i < 200 && profiles.CopyText != text; i++) await Task.Delay(10); Assert.Equal(text, profiles.CopyText); }
        profiles.Copy.Execute(null);
        Assert.Equal((0, "Перезаписати інші?"), (copies, profiles.CopyText));
        profiles.Copy.Execute(null);
        await Until("Повернути, як було");
        profiles.Copy.Execute(null);
        await Until("Записати в усі");
        Assert.Equal((1, 1), (copies, restores));
    }
}
