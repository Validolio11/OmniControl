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
        if (SleepCode(minutes) is not { } step) return false;
        return Open<bool?>(link =>
        {
            if (ReadState(link) == null || link.Ask(0x51, 0x38, 0, 0, step) == null
                // Without this the time is forgotten as soon as another profile is chosen.
                || link.Ask(0x50, 0x55) == null) return false;
            Thread.Sleep(200);
            return ReadState(link)?.SleepMinutes == minutes;
        }) == true;
    }

    /// <summary>The number the devices know for a time; mice and keyboards count alike.</summary>
    internal static byte? SleepCode(int minutes) => minutes == 0 ? Forever : Array.IndexOf(SleepSteps, minutes) is >= 0 and var step ? (byte)step : null;
    internal static int? SleepOf(byte code) => code == Forever ? 0 : code < SleepSteps.Length ? SleepSteps[code] : null;

    // ===== Profiles, 1 to 5, and 6 for the ordinary one =====

    /// <summary>The profile in use. Null while the keyboard does not answer.</summary>
    public static int? ActiveProfile() => Open(link => AsusMemory.KeyboardActive(link.Ask));
    public static bool SetProfile(int number) => Open<bool?>(link => ReadState(link) == null ? null : AsusMemory.PickKeyboard(link.Ask, number)) == true;
    public static ProfileCopy<KeyboardProfile>? CopyToAll(Func<int, IReadOnlyDictionary<int, int>> keys) => Open(link => ReadState(link) == null ? null : AsusMemory.CopyKeyboard(link.Ask, keys));
    public static bool Restore(Func<int, IReadOnlyDictionary<int, int>> keys, IReadOnlyDictionary<int, KeyboardProfile> before)
        => Open<bool?>(link => ReadState(link) == null ? null : AsusMemory.RestoreKeyboard(link.Ask, keys, before)) == true;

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
                if (AsusLink.Open(device, use) is { } result) return result;
            return default;
        }
    }

    private static AsusKeyboardState? ReadState(AsusLink link) => link.Ask(0x12, 0x01) is { } reply ? Parse(reply) : null;

    /// <summary>The reply starts at the command, without the report number.</summary>
    public static AsusKeyboardState? Parse(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 12 || reply[10] is 0 or > 100) return null;
        return SleepOf(reply[6]) is { } minutes ? new AsusKeyboardState(reply[10], minutes) : null;
    }
}
