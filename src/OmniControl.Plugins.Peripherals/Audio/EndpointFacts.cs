using System.Runtime.InteropServices;

namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>Reads one property of an audio device. NAudio walks through all of them for each question, which takes hundreds of milliseconds.</summary>
internal static class EndpointFacts
{
    private static readonly Key NameKey = new(new("a45c254e-df1c-4efd-8020-67d146a850e0"), 14), BusKey = new(NameKey.Set, 24), FormKey = new(new("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);

    public static string? Name(string id) => Read(id, NameKey) as string;
    public static string? Bus(string id) => Read(id, BusKey) as string;
    public static uint? FormFactor(string id) => Read(id, FormKey) is uint form ? form : null;

    /// <summary>
    /// Windows has one such object for the whole program, and NAudio may have wrapped it first. A class of our own cannot be
    /// laid over it then, so it is asked for by number and used only through interfaces.
    /// </summary>
    internal static readonly Lazy<object> Devices = new(() => Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!);

    private static object? Read(string id, Key key)
    {
        IDevice? device = null;
        IStore? store = null;
        try
        {
            if (((IDevices)Devices.Value).GetDevice(id, out device) != 0 || device.OpenPropertyStore(0, out store) != 0 || store.GetValue(key, out var value) != 0) return null;
            try { return value.Kind switch { 31 => Marshal.PtrToStringUni(value.Data), 19 => (uint)value.Data.ToInt64(), _ => null }; }
            finally { PropVariantClear(ref value); }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { return null; }
        finally
        {
            // Not left to the garbage collector: a list of devices asks dozens of times.
            foreach (object? used in new object?[] { store, device }) if (used != null) Marshal.ReleaseComObject(used);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private readonly struct Key(Guid set, uint id) { public readonly Guid Set = set; public readonly uint Id = id; }
    [StructLayout(LayoutKind.Sequential)] private struct Variant { public ushort Kind; private readonly ushort _a, _b, _c; public IntPtr Data; private readonly IntPtr _rest; }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref Variant value);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevices
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IntPtr device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        [PreserveSig] int Activate(in Guid id, uint context, IntPtr parameters, out IntPtr result);
        [PreserveSig] int OpenPropertyStore(uint access, out IStore store);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out Key key);
        [PreserveSig] int GetValue(in Key key, out Variant value);
    }
}
