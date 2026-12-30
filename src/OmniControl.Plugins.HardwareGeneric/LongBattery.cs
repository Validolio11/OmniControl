using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using OmniControl.Core.Models;

namespace OmniControl.Plugins.HardwareGeneric;

/// <summary>
/// The Windows side of a long battery life: no processor boost and the energy saver of Windows.
/// The panel keeps its rate here: at 60 Hz the one of an AORUS 16X, driven by the NVIDIA card, flickered whenever something was drawn.
/// On the built-in card it does not, so the battery mode of the graphics sets it (MainViewModel.Graphics).
/// The power plan is changed only in its battery half, so the charger always brings full speed.
/// </summary>
public static class LongBattery
{
    /// <summary>What versions up to 1.34.0 set without the charger. Still known, so that it can be taken back.</summary>
    private const int CalmHertz = 60;
    private static readonly Guid MostEfficient = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    private static readonly Guid Processor = new("54533251-82be-4824-96c1-47b60b740d00"), BoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");
    private static readonly Guid Saver = new("de830923-a562-41af-a086-e3a2c6bad2da"), SaverThreshold = new("e69653ca-cf7f-4f05-aa73-cb833fa90ad4");

    public static BeforeBattery Enter(BeforeBattery? kept = null)
    {
        // After a crash the values of now are already the saving ones.
        if (kept != null) GiveHertzBack(kept);
        var scheme = kept?.Scheme ?? Scheme();
        var before = kept is null ? new BeforeBattery(null, Overlay(), Read(scheme, Processor, BoostMode), Read(scheme, Saver, SaverThreshold), scheme) : kept with { Hertz = null, Scheme = scheme };
        if (before.Boost != null) Write(scheme, Processor, BoostMode, 0);
        if (before.SaverFrom != null) Write(scheme, Saver, SaverThreshold, 100);
        Commit(scheme);
        if (before.Overlay != null) SetOverlay(MostEfficient);
        return before;
    }

    public static void Leave(BeforeBattery before)
    {
        var scheme = before.Scheme ?? Scheme();
        if (before.Boost is { } boost) Write(scheme, Processor, BoostMode, boost);
        if (before.SaverFrom is { } from) Write(scheme, Saver, SaverThreshold, from);
        Commit(scheme);
        if (before.Overlay is { } overlay) SetOverlay(overlay);
        GiveHertzBack(before);
    }

    /// <summary>A rate chosen by the user in the meantime stays.</summary>
    private static void GiveHertzBack(BeforeBattery before)
    {
        if (before.Hertz is { } hertz && Hertz() == CalmHertz) SetHertz(hertz);
    }

    /// <summary>
    /// The panel of the laptop is driven by the NVIDIA card. Then the card cannot sleep, and switching it off would leave no picture.
    /// Null when there is no panel to ask about. This does not wake the card.
    /// </summary>
    public static bool? IsPanelOnNvidia() => Panel() is { } p && Info(p.TargetAdapter, 0, 4, 276) is { } name ? IsNvidia(Text(name)) : null;

    /// <summary>Any picture, also on a monitor. Null when it cannot be told.</summary>
    public static bool? IsAnyScreenOnNvidia()
    {
        if (ExternalMonitor.Read() is not var (paths, _) || paths.Length == 0) return null;
        for (int at = 0; at + ExternalMonitor.PathSize <= paths.Length; at += ExternalMonitor.PathSize)
        {
            if (Info(paths[(at + 20)..(at + 28)], 0, 4, 276) is not { } name) return null;
            if (IsNvidia(Text(name))) return true;
        }
        return false;
    }

    public static bool IsNvidia(string adapterPath) => adapterPath.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase);

    public static int? Hertz() => Panel() is { } p && Mode(p.Name, Current) is { } mode ? (int)U32(mode, Frequency) : null;

    public static bool SetHertz(int hertz)
    {
        if (Panel() is not { } p || Mode(p.Name, Current) is not { } now) return false;
        // Only a rate the panel offers at its present size.
        for (uint i = 0; Mode(p.Name, i) is { } mode; i++)
            if (U32(mode, Frequency) == hertz && U32(mode, Wide) == U32(now, Wide) && U32(mode, High) == U32(now, High) && U32(mode, Bits) == U32(now, Bits))
            {
                BinaryPrimitives.WriteUInt32LittleEndian(now.AsSpan(Frequency), (uint)hertz);
                BinaryPrimitives.WriteUInt32LittleEndian(now.AsSpan(Fields), 0x400000);
                return ChangeDisplaySettingsExW(p.Name, now, IntPtr.Zero, 0, IntPtr.Zero) == 0;
            }
        return false;
    }

    // ===== Panel =====

    private const uint Current = 0xFFFFFFFF;
    // DEVMODEW
    private const int ModeBytes = 220, SizeAt = 68, Fields = 72, Bits = 168, Wide = 172, High = 176, Frequency = 184;

    private static (string Name, byte[] TargetAdapter)? Panel()
    {
        if (ExternalMonitor.Read() is not var (paths, _)) return null;
        var (own, _) = ExternalMonitor.Split(paths);
        if (own.Length < ExternalMonitor.PathSize) return null;
        return Info(own[..8], U32(own, 8), 1, 84) is { } source ? (Text(source), own[20..28]) : null;
    }

    private static byte[]? Info(byte[] adapter, uint id, uint what, int size)
    {
        var ask = new byte[size];
        BinaryPrimitives.WriteUInt32LittleEndian(ask, what);
        BinaryPrimitives.WriteUInt32LittleEndian(ask.AsSpan(4), (uint)size);
        adapter.CopyTo(ask, 8);
        BinaryPrimitives.WriteUInt32LittleEndian(ask.AsSpan(16), id);
        return DisplayConfigGetDeviceInfo(ask) == 0 ? ask : null;
    }

    private static string Text(byte[] info) => Encoding.Unicode.GetString(info, 20, info.Length - 20).Split('\0')[0];
    private static uint U32(byte[] b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at));

    private static byte[]? Mode(string name, uint index)
    {
        var mode = new byte[ModeBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(mode.AsSpan(SizeAt), ModeBytes);
        return EnumDisplaySettingsW(name, index, mode) ? mode : null;
    }

    // ===== Power plan =====

    private static uint? Read(Guid? scheme, Guid group, Guid setting)
        => scheme is { } active && PowerReadDCValueIndex(IntPtr.Zero, active, group, setting, out uint value) == 0 ? value : null;

    private static void Write(Guid? scheme, Guid group, Guid setting, uint value)
    {
        if (scheme is { } active) PowerWriteDCValueIndex(IntPtr.Zero, active, group, setting, value);
    }

    private static void Commit(Guid? scheme) { if (scheme is { } active && active == Scheme()) PowerSetActiveScheme(IntPtr.Zero, active); }

    private static Guid? Scheme()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var p) != 0) return null;
        try { return Marshal.PtrToStructure<Guid>(p); } finally { LocalFree(p); }
    }

    private static Guid? Overlay()
    {
        try { return PowerGetActualOverlayScheme(out var now) == 0 ? now : null; } catch (EntryPointNotFoundException) { return null; }
    }

    private static void SetOverlay(Guid overlay)
    {
        try { PowerSetActiveOverlayScheme(overlay); } catch (EntryPointNotFoundException) { }
    }

    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo([In, Out] byte[] packet);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string device, uint mode, [In, Out] byte[] devMode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsExW(string device, byte[] devMode, IntPtr window, uint flags, IntPtr param);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr root, in Guid scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, in Guid scheme, in Guid group, in Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr root, in Guid scheme, in Guid group, in Guid setting, uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActualOverlayScheme(out Guid overlay);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveOverlayScheme(Guid overlay);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}
