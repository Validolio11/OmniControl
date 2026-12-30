using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>
/// Volume of the speakers built into a monitor, over its own control channel (DDC/CI), like the buttons on its case.
/// Windows does not see this volume, so the output can look switched on and still be silent.
/// </summary>
public static class MonitorSpeakers
{
    private const byte SpeakerVolume = 0x62;

    /// <summary>Null when the monitor is not found or does not offer this.</summary>
    public static int? Get(string monitor) => Use<int?>(monitor, handle => Read(handle));

    /// <summary>True only when the monitor reports the new volume back.</summary>
    public static bool Set(string monitor, int volume) => Use(monitor, handle =>
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            SetVCPFeature(handle, SpeakerVolume, (uint)volume);
            Thread.Sleep(80); // monitors answer slowly
            if (Read(handle) == volume) return true;
        }
        return false;
    });

    private static int? Read(IntPtr handle)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (GetVCPFeatureAndVCPFeatureReply(handle, SpeakerVolume, IntPtr.Zero, out uint now, out uint most) && most > 0) return (int)now;
            Thread.Sleep(50);
        }
        return null;
    }

    private static T? Use<T>(string monitor, Func<IntPtr, T?> action)
    {
        T? result = default;
        bool done = false;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (screen, _, _, _) =>
        {
            var info = new ScreenInfo { Size = Marshal.SizeOf<ScreenInfo>() };
            var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (!GetMonitorInfoW(screen, ref info) || !EnumDisplayDevicesW(info.Name, 0, ref device, 0)) return true;
            if (!Names(device.Id.Split('\\').ElementAtOrDefault(1) ?? "").Contains(monitor, StringComparer.OrdinalIgnoreCase)) return true;
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(screen, out uint count)) return true;
            var physical = new PhysicalMonitor[count];
            if (!GetPhysicalMonitorsFromHMONITOR(screen, count, physical)) return true;
            foreach (var one in physical)
            {
                if (!done) (result, done) = (action(one.Handle), true);
                DestroyPhysicalMonitor(one.Handle);
            }
            return !done;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>The audio output is called by the name the monitor gives in its EDID.</summary>
    private static IEnumerable<string> Names(string model)
    {
        using var all = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{model}");
        foreach (var id in all?.GetSubKeyNames() ?? Array.Empty<string>())
        {
            using var key = all!.OpenSubKey($@"{id}\Device Parameters");
            if (key?.GetValue("EDID") is byte[] edid && NameIn(edid) is { } name) yield return name;
        }
    }

    public static string? NameIn(byte[] edid)
    {
        // Four descriptors of 18 bytes; the one marked 0xFC holds the name.
        for (int at = 54; at + 18 <= Math.Min(edid.Length, 126); at += 18)
            if (edid[at] == 0 && edid[at + 1] == 0 && edid[at + 3] == 0xFC)
                return Encoding.ASCII.GetString(edid, at + 5, 13).Split('\n')[0].Trim();
        return null;
    }

    private delegate bool ScreenProc(IntPtr screen, IntPtr dc, IntPtr area, IntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    private struct PhysicalMonitor { public IntPtr Handle; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ScreenInfo { public int Size, L, T, R, B, WorkL, WorkT, WorkR, WorkB; public uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, ScreenProc each, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr screen, ref ScreenInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevicesW(string screen, uint index, ref DisplayDevice device, uint flags);
    [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr screen, out uint count);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr screen, uint count, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")] private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr monitor, byte code, IntPtr type, out uint now, out uint most);
    [DllImport("dxva2.dll")] private static extern bool SetVCPFeature(IntPtr monitor, byte code, uint value);
    [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitor(IntPtr monitor);
}
