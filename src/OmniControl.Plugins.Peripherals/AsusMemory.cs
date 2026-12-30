namespace OmniControl.Plugins.Peripherals;

/// <summary>What one profile of a ROG mouse keeps, as far as this program changes it. Raw values, so nothing is lost on the way back.</summary>
public sealed record MouseProfile(string Dpi, byte Rate, byte Snapping, byte Sleep, byte LowBattery);

/// <summary>What one profile of a ROG keyboard keeps. Its keys cannot be read, only those changed by this program are known.</summary>
public sealed record KeyboardProfile(byte Sleep, IReadOnlyDictionary<int, int> Keys);

/// <summary>Profiles before they were written over, by their number; what is missing was not touched.</summary>
public sealed record ProfileCopy<T>(bool IsDone, IReadOnlyDictionary<int, T> Before);

/// <summary>
/// Profiles in the memory of ROG devices. Only the active profile can be read or written, so the others are visited one after
/// another and the user's own is always chosen again. The mouse counts from 0. The keyboard reports 1 to 5, and 6 for the
/// ordinary one, which is called 0 when it is chosen. Checked on a Keris II Ace and a Falchion RX Low Profile.
/// </summary>
public static class AsusMemory
{
    public const int MouseProfiles = 5, KeyboardProfiles = 6;

    /// <summary>A question to the device and its answer without the report number; null when it is silent.</summary>
    public delegate byte[]? Talk(params byte[] command);

    /// <summary>The device needs a moment after a profile has been chosen.</summary>
    internal static int PauseMs { get; set; } = 200;

    // ===== Mouse =====

    public static int? MouseActive(Talk talk) => talk(0x12, 0x00) is { Length: > 10 } reply && reply[10] < MouseProfiles ? reply[10] : null;

    public static bool PickMouse(Talk talk, int number)
        => number is >= 0 and < MouseProfiles && Pick(() => talk(0x50, 0x02, (byte)number), () => MouseActive(talk), number) && talk(0x50, 0x03) != null;

    public static MouseProfile? ReadMouse(Talk talk)
    {
        if (talk(0x12, 0x04, 0x02) is not { Length: >= 20 } dpi || talk(0x12, 0x04) is not { Length: > 16 } settings || talk(0x12, 0x07) is not { Length: > 6 } power) return null;
        byte fast = (byte)(settings[12] >> 4);
        return new(Convert.ToHexString(dpi, 4, 16), fast > 0 ? fast : (byte)(settings[12] & 0x07), settings[16], power[5], power[6]);
    }

    public static bool WriteMouse(Talk talk, MouseProfile wanted)
    {
        if (ReadMouse(talk) is not { } now) return false;
        if (now == wanted) return true;
        var dpi = Convert.FromHexString(wanted.Dpi);
        for (byte stage = 0; now.Dpi != wanted.Dpi && stage < 4; stage++)
            if (talk(new byte[] { 0x51, 0x31, stage, 0 }.Concat(dpi.Skip(stage * 4).Take(4)).ToArray()) == null) return false;
        if (now.Rate != wanted.Rate && talk(0x51, 0x31, 4, 0, wanted.Rate) == null) return false;
        if (now.Snapping != wanted.Snapping && talk(0x51, 0x31, 6, 0, wanted.Snapping) == null) return false;
        if ((now.Sleep, now.LowBattery) != (wanted.Sleep, wanted.LowBattery) && talk(0x51, 0x37, 0, 0, wanted.Sleep, 0, wanted.LowBattery) == null) return false;
        if (talk(0x50, 0x03) == null) return false;
        return Settles(() => ReadMouse(talk) == wanted);
    }

    /// <summary>Writes the active profile into all the others. When one of them refuses, those already written get their own back.</summary>
    public static ProfileCopy<MouseProfile> CopyMouse(Talk talk)
    {
        if (ReadMouse(talk) is not { } model) return Nothing<MouseProfile>();
        var copy = Visit(MouseActive(talk), Enumerable.Range(0, MouseProfiles), n => PickMouse(talk, n), _ => ReadMouse(talk), _ => WriteMouse(talk, model));
        if (!copy.IsDone && copy.Before.Count > 0) RestoreMouse(talk, copy.Before);
        return copy;
    }

    public static bool RestoreMouse(Talk talk, IReadOnlyDictionary<int, MouseProfile> before)
        => Visit(MouseActive(talk), before.Keys, n => PickMouse(talk, n), _ => ReadMouse(talk), n => WriteMouse(talk, before[n])).IsDone;

    // ===== Keyboard =====

    public static int? KeyboardActive(Talk talk) => talk(0x12, 0x00) is { Length: > 10 } reply && reply[10] is >= 1 and <= KeyboardProfiles ? reply[10] : null;

    public static bool PickKeyboard(Talk talk, int number)
        => number is >= 1 and <= KeyboardProfiles && Pick(() => talk(0x51, 0x00, 0, 0, (byte)(number % KeyboardProfiles)), () => KeyboardActive(talk), number);

    /// <param name="keys">The changed keys of each profile, as far as they are known.</param>
    public static ProfileCopy<KeyboardProfile> CopyKeyboard(Talk talk, Func<int, IReadOnlyDictionary<int, int>> keys)
    {
        if (KeyboardActive(talk) is not { } mine || KeyboardSleep(talk) is not { } sleep) return Nothing<KeyboardProfile>();
        var model = new KeyboardProfile(sleep, new Dictionary<int, int>(keys(mine)));
        // What was only tried so far is lost when the profile is left.
        if (talk(0x50, 0x55) == null) return Nothing<KeyboardProfile>();
        var copy = Visit(mine, Enumerable.Range(1, KeyboardProfiles), n => PickKeyboard(talk, n), n => ReadKeyboard(talk, keys(n)), n => WriteKeyboard(talk, keys(n), model));
        // How far the last one got is unknown, so every key of the model counts as written.
        if (!copy.IsDone && copy.Before.Count > 0) RestoreKeyboard(talk, _ => model.Keys, copy.Before);
        return copy;
    }

    public static bool RestoreKeyboard(Talk talk, Func<int, IReadOnlyDictionary<int, int>> keys, IReadOnlyDictionary<int, KeyboardProfile> before)
        => Visit(KeyboardActive(talk), before.Keys, n => PickKeyboard(talk, n), n => ReadKeyboard(talk, keys(n)), n => WriteKeyboard(talk, keys(n), before[n])).IsDone;

    private static byte? KeyboardSleep(Talk talk) => talk(0x12, 0x01) is { Length: > 6 } reply ? reply[6] : null;

    private static KeyboardProfile? ReadKeyboard(Talk talk, IReadOnlyDictionary<int, int> keys)
        => KeyboardSleep(talk) is { } sleep ? new(sleep, new Dictionary<int, int>(keys)) : null;

    private static bool WriteKeyboard(Talk talk, IReadOnlyDictionary<int, int> now, KeyboardProfile wanted)
    {
        foreach (int key in now.Keys.Union(wanted.Keys.Keys).ToArray())
        {
            // A key without another action gets its own one back.
            int action = wanted.Keys.TryGetValue(key, out int code) ? code : key;
            if (now.TryGetValue(key, out int old) && old == action) continue;
            if (talk(0x51, 0x20, (byte)key, 0, (byte)action, (byte)(action >> 8)) is not { } reply || !AsusKeyboard.IsKept(reply, key, action)) return false;
        }
        if (KeyboardSleep(talk) != wanted.Sleep && talk(0x51, 0x38, 0, 0, wanted.Sleep) == null) return false;
        return talk(0x50, 0x55) != null && Settles(() => KeyboardSleep(talk) == wanted.Sleep);
    }

    // ===== Both =====

    private static ProfileCopy<T> Nothing<T>() => new(false, new Dictionary<int, T>());

    private static ProfileCopy<T> Visit<T>(int? mine, IEnumerable<int> numbers, Func<int, bool> pick, Func<int, T?> read, Func<int, bool> write) where T : class
    {
        if (mine is not { } own) return Nothing<T>();
        var before = new Dictionary<int, T>();
        bool ok = true;
        try
        {
            foreach (int number in numbers.Where(n => n != own).ToArray())
            {
                if (!(ok = pick(number) && read(number) is { } old && before.TryAdd(number, old) && write(number))) break;
            }
        }
        finally
        {
            // Whatever has happened, the user goes on with the own profile.
            for (int i = 0; i < 3 && !pick(own); i++) Thread.Sleep(PauseMs);
        }
        return new(ok, before);
    }

    private static bool Pick(Func<byte[]?> choose, Func<int?> active, int number) => active() == number || choose() != null && Settles(() => active() == number);

    private static bool Settles(Func<bool> isDone)
    {
        for (int i = 0; i < 5; i++)
        {
            Thread.Sleep(PauseMs);
            if (isDone()) return true;
        }
        return false;
    }
}
