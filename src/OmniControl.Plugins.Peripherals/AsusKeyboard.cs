namespace OmniControl.Plugins.Peripherals;

/// <summary>Charge in percent, and after how many idle minutes the keyboard goes to sleep; 0 means never.</summary>
public sealed record AsusKeyboardState(int Battery, int SleepMinutes);

/// <summary>
/// Settings kept in the memory of a ROG keyboard behind the ROG Omni receiver. Only models whose answers have been
/// seen are offered, because other keyboards put the same values in other places.
/// </summary>
public static class AsusKeyboard
{
    private const uint SettingsUsage = 0xFF000001;
    private const byte Forever = 0xFF;
    /// <summary>The place in the list is the number the keyboard knows.</summary>
    private static readonly int[] SleepSteps = { 1, 2, 3, 5, 10 };

    public static AsusKeyboardState? Read() => Open(ReadState);

    /// <summary>True only when the keyboard reports the new time back.</summary>
    public static bool SetSleep(int minutes)
    {
        int step = minutes == 0 ? Forever : Array.IndexOf(SleepSteps, minutes);
        if (step < 0) return false;
        return Open<bool?>(link =>
        {
            if (ReadState(link) == null || link.Ask(0x51, 0x38, 0, 0, (byte)step) == null) return false;
            Thread.Sleep(200);
            return ReadState(link)?.SleepMinutes == minutes;
        }) == true;
    }

    /// <summary>The set of keys in use, chosen on the keyboard itself. Null while it does not answer.</summary>
    public static int? ActiveProfile() => Open(link => link.Ask(0x12, 0x00) is { Length: > 10 } reply ? (int?)reply[10] : null);

    /// <summary>Gives a key another action; its own code brings the ordinary one back. True only when the keyboard repeats the same change.</summary>
    public static bool SetKey(int key, int action)
        => key is > 0 and < 256 && action is > 0 and < 65536 && Open<bool?>(link =>
            link.Ask(0x51, 0x20, (byte)key, 0, (byte)action, (byte)(action >> 8)) is { } reply && IsKept(reply, key, action) && link.Ask(0x50, 0x55) != null) == true;

    public static bool IsKept(ReadOnlySpan<byte> reply, int key, int action)
        => reply.Length > 5 && reply[2] == key && (reply[4] | reply[5] << 8) == action;

    private static T? Open<T>(Func<AsusLink, T?> use)
    {
        lock (AsusLink.Gate)
        {
            foreach (var device in AsusLink.Find(SettingsUsage, AsusReceiver.ProductId))
                return AsusLink.Open(device, use);
            return default;
        }
    }

    private static AsusKeyboardState? ReadState(AsusLink link) => link.Ask(0x12, 0x01) is { } reply ? Parse(reply) : null;

    /// <summary>The reply starts at the command, without the report number.</summary>
    public static AsusKeyboardState? Parse(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 12 || reply[10] is 0 or > 100) return null;
        return reply[6] == Forever ? new AsusKeyboardState(reply[10], 0)
            : reply[6] < SleepSteps.Length ? new AsusKeyboardState(reply[10], SleepSteps[reply[6]]) : null;
    }
}
