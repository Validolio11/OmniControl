using System.Buffers.Binary;
using HidSharp;

namespace OmniControl.Plugins.Peripherals;

public sealed record AsusMouseState(int[] Dpi, int ActiveStage, int PollingHz, int DebounceMs, bool AngleSnapping, int? Battery, bool HasBooster = false, int? Profile = null, int? SleepMinutes = null);

/// <summary>
/// Settings kept in the memory of an ASUS ROG mouse, wired or behind the ROG Omni receiver.
/// A mouse is offered only after it has answered with values that make sense, so nothing is written blindly.
/// </summary>
public static class AsusMouse
{
    private const uint SettingsUsage = 0xFF010001;
    private const int Stages = 4, RateField = 4, SnappingField = 6;
    public static readonly int[] Rates = { 125, 250, 500, 1000, 2000, 4000, 8000 };
    /// <summary>The highest rate without the ROG Polling Rate Booster between the receiver and the computer.</summary>
    public const int PlainRate = 1000;

    public static AsusMouseState? Read()
    {
        lock (AsusLink.Gate)
        {
            foreach (var device in Candidates())
                if (AsusLink.Open(device, ReadState) is { } state) return state;
            return null;
        }
    }

    public static bool SetDpi(int stage, int dpi) => Write((byte)stage, (ushort)((Math.Clamp(dpi, 100, 36000) - 50) / 50), both: true);
    /// <summary>True only when the mouse reports the new rate back.</summary>
    public static bool SetRate(int hz) => Array.IndexOf(Rates, hz) is >= 0 and var index
        && Write(RateField, (ushort)index, may: s => hz <= PlainRate || s.HasBooster, isDone: s => s.PollingHz == hz);
    /// <summary>0 means never. The warning about a low charge shares the command and stays as it is.</summary>
    public static bool SetSleep(int minutes) => AsusKeyboard.SleepCode(minutes) is { } code
        && Use<bool?>(talk => AsusMemory.ReadMouse(talk) is { } now ? AsusMemory.WriteMouse(talk, now with { Sleep = code }) : null) == true;

    // ===== Profiles, numbered from 0 =====

    public static bool SetProfile(int number) => Use<bool?>(talk => AsusMemory.PickMouse(talk, number)) == true;
    public static ProfileCopy<MouseProfile>? CopyToAll() => Use(AsusMemory.CopyMouse);
    public static bool Restore(IReadOnlyDictionary<int, MouseProfile> before) => Use<bool?>(talk => AsusMemory.RestoreMouse(talk, before)) == true;

    /// <summary>Only a mouse that has answered with values that make sense.</summary>
    private static T? Use<T>(Func<AsusMemory.Talk, T?> work)
    {
        lock (AsusLink.Gate)
        {
            foreach (var device in Candidates())
            {
                bool isKnown = false;
                var done = AsusLink.Open(device, link => (isKnown = ReadState(link) is { Profile: not null }) ? work(link.Ask) : default);
                if (isKnown) return done;
            }
            return default;
        }
    }

    public static bool SetAngleSnapping(bool on) => Write(SnappingField, (ushort)(on ? 1 : 0));

    /// <summary>
    /// Light kept in the mouse itself, so it stays without this program. True only when the mouse reports the new
    /// light back. Mode numbers: 0 static, 1 breathing, 2 colour cycle, 0xF0 off; brightness is a percentage.
    /// </summary>
    public static bool SetLight(byte mode, int brightness, byte r, byte g, byte b)
    {
        lock (AsusLink.Gate)
        {
            foreach (var device in Candidates())
            {
                bool? done = AsusLink.Open<bool?>(device, link =>
                {
                    if (ReadState(link) == null) return null;
                    byte level = (byte)Math.Clamp(brightness, 0, 100);
                    if (link.Ask(0x51, 0x28, 0, 0, mode, level, r, g, b) == null || link.Ask(0x50, 0x03) == null) return false;
                    return link.Ask(0x12, 0x03, 0) is { } kept && IsLight(kept, mode, level, r, g, b);
                });
                if (done.HasValue) return done.Value;
            }
            return false;
        }
    }

    public static bool IsLight(ReadOnlySpan<byte> kept, byte mode, byte level, byte r, byte g, byte b)
        => kept.Length > 8 && (mode > 6 ? kept[4] > 6 : kept[4] == mode && kept[5] == level && kept[6] == r && kept[7] == g && kept[8] == b);

    /// <summary>Changes one value, stores it in the mouse, and tells whether the mouse accepted it.</summary>
    private static bool Write(byte field, ushort value, bool both = false, Func<AsusMouseState, bool>? may = null, Func<AsusMouseState, bool>? isDone = null)
    {
        lock (AsusLink.Gate)
        {
            foreach (var device in Candidates())
            {
                bool? done = AsusLink.Open<bool?>(device, link =>
                {
                    if (ReadState(link) is not { } before) return null;
                    if (may?.Invoke(before) == false) return false;
                    var low = (byte)value;
                    var high = (byte)(value >> 8);
                    // Newer sensors keep a separate value for each axis, so both get the same one.
                    var ok = both ? link.Ask(0x51, 0x31, field, 0, low, high, low, high) : link.Ask(0x51, 0x31, field, 0, low, high);
                    if (ok == null || link.Ask(0x50, 0x03) == null) return false;
                    if (isDone == null) return true;
                    // The radio link needs a moment to change over.
                    for (int i = 0; i < 4; i++)
                    {
                        Thread.Sleep(150);
                        if (ReadState(link) is { } now && isDone(now)) return true;
                    }
                    return false;
                });
                if (done.HasValue) return done.Value;
            }
            return false;
        }
    }

    private static AsusMouseState? ReadState(AsusLink link)
        => link.Ask(0x12, 0x04, 0x02) is { } dpi && link.Ask(0x12, 0x04) is { } settings
            ? Parse(dpi, settings, link.Ask(0x12, 0x00), link.Ask(0x12, 0x07), link.Ask(0x7D, 0x20, 0x02)) : null;

    /// <summary>Replies start at the command, without the report number.</summary>
    public static AsusMouseState? Parse(ReadOnlySpan<byte> dpi, ReadOnlySpan<byte> settings, ReadOnlySpan<byte> profile, ReadOnlySpan<byte> power, ReadOnlySpan<byte> booster = default)
    {
        if (dpi.Length < 20 || settings.Length < 17) return null;
        var levels = new int[Stages];
        for (int i = 0; i < Stages; i++)
        {
            int x = BinaryPrimitives.ReadUInt16LittleEndian(dpi[(4 + 4 * i)..]), y = BinaryPrimitives.ReadUInt16LittleEndian(dpi[(6 + 4 * i)..]);
            levels[i] = x * 50 + 50;
            // Older models answer in another layout, where the two numbers belong to different levels.
            if (x != y || levels[i] is < 100 or > 50000) return null;
        }
        // With the booster the upper half of the byte is the rate in use; the lower half stays the one without it.
        bool hasBooster = booster.Length > 4 && booster[4] == 1;
        int plain = settings[12] & 0x07, rate = hasBooster && settings[12] >> 4 is > 0 and var fast ? fast : plain;
        if (rate >= Rates.Length || settings[14] > 7) return null;
        int stage = profile.Length > 11 && profile[11] is >= 1 and <= Stages ? profile[11] - 1 : 0;
        int? battery = power.Length > 4 && power[4] is > 0 and <= 100 ? power[4] : null;
        return new AsusMouseState(levels, stage, Rates[rate], 4 + 4 * settings[14], settings[16] == 1, battery, hasBooster,
            profile.Length > 10 && profile[10] < AsusMemory.MouseProfiles ? profile[10] : null, power.Length > 5 ? AsusKeyboard.SleepOf(power[5]) : null);
    }

    private static IEnumerable<HidDevice> Candidates() => AsusLink.Find(SettingsUsage);
}

/// <summary>The ROG Omni receiver passes outside colours on to the keyboard only after it was told to.</summary>
public static class AsusReceiver
{
    public const int ProductId = 0x1ACE;

    public static bool AllowColours()
    {
        // Both lighting interfaces share this receiver command with the keyboard settings.
        lock (AsusLink.Gate) return AllowColoursCore();
    }

    private static bool AllowColoursCore()
    {
        foreach (var device in DeviceList.Local.GetHidDevices(0x0B05, ProductId))
        {
            try
            {
                if (device.GetMaxOutputReportLength() < 64 || !device.GetReportDescriptor().DeviceItems.Any(i => i.Usages.GetAllValues().Contains(0xFF000001u))
                    || !device.TryOpen(out var stream)) continue;
                using (stream)
                {
                    stream.ReadTimeout = 300;
                    stream.WriteTimeout = 500;
                    var output = device.GetReportDescriptor().OutputReports.FirstOrDefault();
                    if (output == null) continue;
                    var packet = new byte[device.GetMaxOutputReportLength()];
                    (packet[0], packet[1], packet[5]) = (output.ReportID, 0x73, 1);
                    stream.Write(packet);
                    for (int i = 0; i < 6; i++)
                        if (stream.Read() is { Length: > 5 } reply && reply[1] == 0x73) return reply[5] == 1;
                }
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException) { }
        }
        return false;
    }
}
