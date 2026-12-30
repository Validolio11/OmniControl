using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;
using OmniControl.Core.Models;
using OmniControl.Plugins.Peripherals;

namespace OmniControl.App.Controls;

// Never use SPI_UPDATEINIFILE for a hold. A second side button can extend the same hold.
internal sealed class PrecisionHold(Func<int> read, Func<int, bool> write)
{
    private int _before, _applied, _held;
    public bool Active => _before != 0;
    public bool Press(Gesture button, int speed)
    {
        if (button is not (Gesture.Back or Gesture.Forward)) return false;
        if (_held == 0)
        {
            if (Active && !Restore()) return false;
            int current = read();
            if (current is < 1 or > 20) return false;
            int target = Math.Clamp(speed, 1, current);
            if (target < current)
            {
                if (!write(target)) return false;
                (_before, _applied) = (current, target);
            }
        }
        _held |= 1 << (int)button;
        return true;
    }

    public bool Release(Gesture button)
    {
        _held &= ~(1 << (int)button);
        return _held != 0 || Restore();
    }

    public bool Restore()
    {
        _held = 0;
        if (!Active) return true;
        // Respect a new speed chosen manually while the button was down.
        int current = read();
        if ((current == 0 || current == _applied) && !write(_before)) return false;
        _before = 0;
        return true;
    }
}

/// <summary>Opt-in shortcuts. Only mouse buttons are hooked. Media keys are registered individually.
/// Raw keyboard input is requested solely for a Falchion reaction and never converted to text.</summary>
internal sealed class AccessoryInput(Action<byte> hit, Action<GestureAction> perform, Action<string> error) : IDisposable
{
    private readonly PrecisionHold _hold = new(WindowsInput.ReadSpeedForHold, WindowsInput.TemporarySpeed);
    private readonly Dictionary<Gesture, GestureAction> _actions = new();
    private readonly Dictionary<nint, bool> _sources = new();
    private readonly DispatcherTimer _retry = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private HwndSource? _window;
    private MouseProc? _hook;
    private nint _mouse;
    private bool _raw;
    private int _speed;

    public static uint IdleSeconds()
    {
        var info = new LastInput { Size = 8 };
        return GetLastInputInfo(ref info) ? unchecked((uint)Environment.TickCount - info.Tick) / 1000 : 0;
    }

    public string Configure(DevicePreferences prefs, bool react)
    {
        var wanted = Wanted(prefs.Actions);
        // An RGB rescan must not interrupt a precision hold or re-register unrelated media keys.
        if (_window != null && _actions.Count == wanted.Count && _speed == prefs.PrecisionSpeed &&
            (_mouse != 0 || !_actions.Keys.Any(g => g <= Gesture.Middle)) &&
            _actions.All(a => wanted.TryGetValue(a.Key, out var action) && action == a.Value))
        {
            if (react != _raw)
            {
                if (!RegisterKeys(react)) return "Windows не надала доступ до реакцій клавіш";
                _raw = react;
                _sources.Clear();
            }
            return "";
        }
        Clear();
        _speed = prefs.PrecisionSpeed;
        if (!react && wanted.Count == 0) return "";
        if (_window == null)
        {
            _window = new HwndSource(new HwndSourceParameters("OmniControl.Input") { WindowStyle = unchecked((int)0x80000000), Width = 0, Height = 0 });
            _window.AddHook(Message);
            WTSRegisterSessionNotification(_window.Handle, 0);
            _retry.Tick += (_, _) => Restore();
        }
        var failed = new List<string>();
        if (react && !(_raw = RegisterKeys(true))) failed.Add("реакція клавіш");
        foreach (var (gesture, action) in wanted)
        {
            if (gesture >= Gesture.Louder && !RegisterHotKey(_window.Handle, (int)gesture, 0x4000, MediaKey(gesture)))
            {
                failed.Add(GestureLabel(gesture));
                continue;
            }
            _actions.Add(gesture, action);
        }
        if (_actions.Keys.Any(k => k <= Gesture.Middle))
        {
            _hook ??= Mouse;
            _mouse = SetWindowsHookExW(14, _hook, GetModuleHandleW(null), 0);
            if (_mouse == 0) failed.Add("кнопки миші");
        }
        return failed.Count == 0 ? "" : $"Windows не надала доступ до дій — {string.Join(", ", failed)}";
    }

    /// <summary>What really has to be caught. The settings may also hold the usual action, or one this version does not know.</summary>
    internal static Dictionary<Gesture, GestureAction> Wanted(IEnumerable<KeyValuePair<Gesture, GestureAction>> actions)
        => actions.Where(a => Enum.IsDefined(a.Key) && Enum.IsDefined(a.Value) && a.Value != GestureAction.Standard
            && !(a.Value == GestureAction.Precision && a.Key > Gesture.Forward)).ToDictionary(a => a.Key, a => a.Value);

    public static string GestureLabel(Gesture key) => key switch
    {
        Gesture.Back => "Бічна 1 · Назад", Gesture.Forward => "Бічна 2 · Вперед", Gesture.Middle => "Натискання коліщатка",
        Gesture.Louder => "Гучніше", Gesture.Quieter => "Тихіше", Gesture.Mute => "Без звуку",
        Gesture.Play => "Грати / пауза", Gesture.Previous => "Попередній трек", _ => "Наступний трек"
    };

    private static uint MediaKey(Gesture key) => key switch
    {
        Gesture.Mute => 0xAD, Gesture.Quieter => 0xAE, Gesture.Louder => 0xAF,
        Gesture.Next => 0xB0, Gesture.Previous => 0xB1, Gesture.Play => 0xB3, _ => 0
    };

    private nint Mouse(int code, nint message, nint data)
    {
        int msg = (int)message;
        if (code >= 0 && msg is 0x207 or 0x208 or 0x20B or 0x20C && (Marshal.ReadInt32(data, 12) & 1) == 0)
        {
            var button = msg is 0x207 or 0x208 ? Gesture.Middle :
                (Marshal.ReadInt32(data, 8) >> 16) == 1 ? Gesture.Back : Gesture.Forward;
            if (_actions.TryGetValue(button, out var action))
            {
                bool down = msg is 0x207 or 0x20B;
                if (action == GestureAction.Precision)
                {
                    if (down && !_hold.Press(button, _speed))
                        _window?.Dispatcher.BeginInvoke(() => error("Windows не змінила швидкість вказівника"));
                    if (!down && !_hold.Release(button)) _retry.Start();
                }
                else if (down) _window?.Dispatcher.BeginInvoke(() => perform(action));
                return 1;
            }
        }
        return CallNextHookEx(0, code, message, data);
    }

    // Send an application command instead of synthesizing a second keystroke.
    public static void Send(GestureAction action)
    {
        int command = action switch
        {
            GestureAction.Back => 1, GestureAction.Forward => 2, GestureAction.Mute => 8, GestureAction.Quieter => 9,
            GestureAction.Louder => 10, GestureAction.Next => 11, GestureAction.Previous => 12, GestureAction.Play => 14, _ => 0
        };
        nint target = GetForegroundWindow();
        if (command != 0 && target != 0) PostMessageW(target, 0x319, target, command << 16);
    }

    private nint Message(nint window, int msg, nint wParam, nint data, ref bool handled)
    {
        switch (msg)
        {
            case 0x312 when _actions.TryGetValue((Gesture)(int)wParam, out var action): // WM_HOTKEY
                handled = true;
                perform(action);
                break;
            case 0xFF when _raw: ReadKey(data); break; // DefWindowProc must still receive WM_INPUT
            case 0xFE: _sources.Clear(); break;
            case 0x219 when wParam is 0x8004 or 7: // removal or device tree change
            case 0x218 when wParam == 4: // suspend
            case 0x11: // query end session
            case 0x2B1: // lock / user switch
                Restore();
                break;
        }
        return 0;
    }

    private bool RegisterKeys(bool enable)
    {
        var device = new RawDevice { Page = 1, Usage = 6, Flags = enable ? 0x2100u : 1u, Window = enable ? _window!.Handle : 0 };
        return RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf<RawDevice>());
    }

    private void ReadKey(nint input)
    {
        uint size = (uint)Marshal.SizeOf<RawKey>();
        if (GetRawInputData(input, 0x10000003, out var key, ref size, (uint)(8 + IntPtr.Size * 2)) != size ||
            key.Type != 1 || key.Device == 0 || (key.Flags & 5) != 0) return;
        if (!_sources.TryGetValue(key.Device, out bool rog))
        {
            uint length = 512;
            var name = new StringBuilder((int)length);
            rog = GetRawInputDeviceInfoW(key.Device, 0x20000007, name, ref length) != uint.MaxValue && IsRog(name.ToString());
            _sources[key.Device] = rog;
        }
        if (rog && Usage(key.Scan, (key.Flags & 2) != 0) is > 0 and var usage) hit(usage);
    }

    internal static bool IsRog(string path) => path.Contains("VID_0B05&PID_1ACE", StringComparison.OrdinalIgnoreCase)
        || path.Contains("VID_0B05&PID_1B06", StringComparison.OrdinalIgnoreCase);

    // Set 1 physical positions to LampInputBinding (USB page 7), independent of the input language.
    internal static byte Usage(ushort scan, bool extended)
    {
        if (extended) return scan switch
        {
            0x1D => 228, 0x38 => 230, 0x5B => 227, 0x48 => 82, 0x4B => 80, 0x4D => 79,
            0x50 => 81, 0x49 => 75, 0x51 => 78, 0x52 => 73, 0x53 => 76, _ => 0
        };
        ReadOnlySpan<byte> usages = [
            0,41,30,31,32,33,34,35,36,37,38,39,45,46,42,43,
            20,26,8,21,23,28,24,12,18,19,47,48,40,224,4,22,
            7,9,10,11,13,14,15,51,52,53,225,49,29,27,6,25,
            5,17,16,54,55,56,229,0,226,44,57];
        return scan < usages.Length ? usages[scan] : (byte)0;
    }

    private void Restore()
    {
        if (_hold.Restore()) _retry.Stop();
        else _retry.Start();
    }

    private void Clear()
    {
        Restore();
        if (_window == null) return;
        if (_mouse != 0) UnhookWindowsHookEx(_mouse);
        _mouse = 0;
        foreach (var key in _actions.Keys.Where(k => k >= Gesture.Louder)) UnregisterHotKey(_window.Handle, (int)key);
        if (_raw) RegisterKeys(false);
        _raw = false;
        _sources.Clear();
        _actions.Clear();
    }

    public void Dispose()
    {
        Clear();
        _retry.Stop();
        for (int attempt = 0; _hold.Active && attempt < 3; attempt++) _hold.Restore();
        if (_window == null) return;
        WTSUnRegisterSessionNotification(_window.Handle);
        _window.Dispose();
        _window = null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Tick; }
    [StructLayout(LayoutKind.Sequential)] private struct RawDevice { public ushort Page, Usage; public uint Flags; public nint Window; }
    [StructLayout(LayoutKind.Sequential)] private struct RawKey
    {
        public uint Type, Size; public nint Device, Param;
        public ushort Scan, Flags, Reserved, VirtualKey; public uint Message, Extra;
    }
    private delegate nint MouseProc(int code, nint msg, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? module);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("user32.dll")] private static extern nint SetWindowsHookExW(int kind, MouseProc callback, nint module, uint id);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint msg, nint data);
    [DllImport("user32.dll")] private static extern bool RegisterRawInputDevices(ref RawDevice device, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(nint input, uint command, out RawKey key, ref uint size, uint header);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint GetRawInputDeviceInfoW(nint device, uint command, StringBuilder result, ref uint length);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd, int id, uint mods, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint msg, nint wp, nint lp);
    [DllImport("wtsapi32.dll")] private static extern bool WTSRegisterSessionNotification(nint window, uint flags);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(nint window);
}
