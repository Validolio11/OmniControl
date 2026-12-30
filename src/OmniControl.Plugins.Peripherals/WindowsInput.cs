using System.Runtime.InteropServices;

namespace OmniControl.Plugins.Peripherals;

/// <summary>Mouse and keyboard settings of Windows. They work with any device and are kept after a restart.</summary>
public static class WindowsInput
{
    private const uint GetMouse = 0x03, SetMouse = 0x04, GetKeyboardSpeed = 0x0A, SetKeyboardSpeed = 0x0B, GetKeyboardDelay = 0x16, SetKeyboardDelay = 0x17,
        SetDoubleClick = 0x20, SetSwap = 0x21, GetStickyKeys = 0x3A, SetStickyKeys = 0x3B, GetScrollLines = 0x68, SetScrollLines = 0x69,
        GetMouseSpeed = 0x70, SetMouseSpeed = 0x71;
    private const uint Save = 0x01 | 0x02; // write to the profile and tell the running programs

    /// <summary>From 1 to 20; 10 leaves the movement as the mouse reports it.</summary>
    public static int PointerSpeed { get => Read(GetMouseSpeed, 10); set => Write(SetMouseSpeed, 0, Math.Clamp(value, 1, 20)); }

    public static int ReadSpeedForHold() => Read(GetMouseSpeed, 0);
    public static bool TemporarySpeed(int value) => value is >= 1 and <= 20 &&
        SystemParametersInfoW(SetMouseSpeed, 0, (IntPtr)value, 0); // never update the user profile

    public static bool Acceleration
    {
        get { var v = new int[3]; return SystemParametersInfoW(GetMouse, 0, v, 0) && v[2] != 0; }
        set => SystemParametersInfoW(SetMouse, 0, value ? new[] { 6, 10, 1 } : new[] { 0, 0, 0 }, Save);
    }

    public static int ScrollLines { get => Read(GetScrollLines, 3); set => Write(SetScrollLines, Math.Clamp(value, 1, 20), 0); }
    public static int DoubleClickMs { get => (int)GetDoubleClickTime(); set => Write(SetDoubleClick, Math.Clamp(value, 200, 900), 0); }
    public static bool SwapButtons { get => GetSystemMetrics(23) != 0; set => Write(SetSwap, value ? 1 : 0, 0); }

    /// <summary>From 0 to 31, about 2 to 30 characters a second.</summary>
    public static int RepeatSpeed { get => Read(GetKeyboardSpeed, 31); set => Write(SetKeyboardSpeed, Math.Clamp(value, 0, 31), 0); }
    /// <summary>From 0 to 3: a quarter of a second to one second.</summary>
    public static int RepeatDelay { get => Read(GetKeyboardDelay, 1); set => Write(SetKeyboardDelay, Math.Clamp(value, 0, 3), 0); }

    /// <summary>Pressing Shift five times opens the Sticky Keys question, which interrupts games.</summary>
    public static bool StickyKeysShortcut
    {
        get => Sticky() is { } keys && (keys.Flags & HotkeyActive) != 0;
        set
        {
            // The other switches live in the same number, so without it nothing is written.
            if (Sticky() is not { } keys) return;
            keys.Flags = value ? keys.Flags | HotkeyActive : keys.Flags & ~HotkeyActive;
            SystemParametersInfoW(SetStickyKeys, keys.Size, ref keys, Save);
        }
    }

    private const uint HotkeyActive = 0x04;
    private static StickyKeys? Sticky()
    {
        var keys = new StickyKeys { Size = (uint)Marshal.SizeOf<StickyKeys>() };
        return SystemParametersInfoW(GetStickyKeys, keys.Size, ref keys, 0) ? keys : null;
    }

    private static int Read(uint action, int fallback) { int value = 0; return SystemParametersInfoW(action, 0, ref value, 0) ? value : fallback; }
    private static void Write(uint action, int number, int pointer) => SystemParametersInfoW(action, (uint)number, (IntPtr)pointer, Save);

    [StructLayout(LayoutKind.Sequential)]
    private struct StickyKeys { public uint Size, Flags; }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool SystemParametersInfoW(uint action, uint number, ref int value, uint save);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SystemParametersInfoW(uint action, uint number, IntPtr value, uint save);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SystemParametersInfoW(uint action, uint number, [In, Out] int[] value, uint save);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SystemParametersInfoW(uint action, uint number, ref StickyKeys value, uint save);
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}
