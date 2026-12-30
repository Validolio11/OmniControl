using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>Headphones paired over Bluetooth, also while they are away. CallIds are their second face: the microphone and the sound of a call.</summary>
public sealed record WirelessHeadset(string Name, string OutputId, bool IsConnected, IReadOnlyList<string> CallIds, bool IsCallModeOn);

/// <summary>
/// What Windows can do for any Bluetooth headphones: call them, and keep them in the good sound. As soon as a program opens
/// their microphone, Bluetooth falls back to the sound of a phone call; without the call mode that cannot happen.
/// </summary>
public static class BluetoothHeadset
{
    public static WirelessHeadset? Find()
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            var all = new List<(string Id, string Name, DeviceState State, bool IsMusic)>();
            foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.All, DeviceState.All))
                using (device)
                    if (AudioKind.IsBluetooth(device))
                        all.Add((device.ID, NameIn(AudioKind.NameOf(device)), device.State, device.DataFlow == DataFlow.Render && AudioKind.FormFactor(device) is AudioKind.Headphones));
            return Choose(all);
        }
        catch (COMException) { return null; }
    }

    public static WirelessHeadset? Choose(IReadOnlyList<(string Id, string Name, DeviceState State, bool IsMusic)> endpoints)
    {
        // The ones that play now come first.
        var music = endpoints.Where(e => e.IsMusic && e.State != DeviceState.NotPresent && e.Name.Length > 0).OrderByDescending(e => e.State == DeviceState.Active).ToList();
        if (music.Count == 0) return null;
        var (id, name, state, _) = music[0];
        var calls = endpoints.Where(e => e.Id != id && !e.IsMusic && e.State != DeviceState.NotPresent && e.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return new WirelessHeadset(name, id, state == DeviceState.Active, calls.Select(c => c.Id).ToArray(), calls.Any(c => c.State != DeviceState.Disabled));
    }

    /// <summary>Windows writes "Headphones (Arctis Nova 5X)".</summary>
    private static string NameIn(string friendly)
    {
        int open = friendly.IndexOf('('), close = friendly.LastIndexOf(')');
        return open >= 0 && close > open + 1 ? friendly[(open + 1)..close] : friendly;
    }

    /// <summary>True only when Windows reports the change back.</summary>
    public static bool SetCallMode(WirelessHeadset headset, bool on)
    {
        if (headset.CallIds.Count == 0 || !headset.CallIds.All(id => DefaultOutput.SetVisible(id, on))) return false;
        for (int i = 0; i < 10; i++)
        {
            if (Find() is { } now && now.OutputId == headset.OutputId && now.IsCallModeOn == on) return true;
            Thread.Sleep(100);
        }
        return false;
    }

    /// <summary>Calls the headphones, which have to be switched on and near. Waits until they play.</summary>
    public static bool Connect(WirelessHeadset headset)
    {
        bool isAsked = Ask(headset.OutputId, Reconnect);
        if (headset.IsCallModeOn) foreach (var id in headset.CallIds) isAsked |= Ask(id, Reconnect);
        for (int i = 0; isAsked && i < 24; i++)
        {
            if (Find() is { } now && now.OutputId == headset.OutputId && now.IsConnected) return true;
            Thread.Sleep(500);
        }
        return false;
    }

    public static bool Disconnect(WirelessHeadset headset)
    {
        bool isAsked = Ask(headset.OutputId, Leave);
        foreach (var id in headset.CallIds) Ask(id, Leave);
        return isAsked;
    }

    // ===== The Bluetooth driver behind an endpoint takes these two requests =====

    private const uint Reconnect = 0, Leave = 1, TypeGet = 1, ClsctxAll = 23;
    private static readonly Guid BluetoothAudio = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");

    private static bool Ask(string endpointId, uint request)
    {
        IDevice? endpoint = null, driver = null;
        object? topology = null, control = null;
        IConnector? connector = null;
        try
        {
            var devices = (IDevices)EndpointFacts.Devices.Value;
            if (devices.GetDevice(endpointId, out endpoint) != 0) return false;
            var topologyId = typeof(ITopology).GUID;
            if (endpoint.Activate(topologyId, ClsctxAll, IntPtr.Zero, out topology) != 0 || ((ITopology)topology).GetConnector(0, out connector) != 0) return false;
            if (connector.GetDeviceIdConnectedTo(out var driverId) != 0 || devices.GetDevice(driverId, out driver) != 0) return false;
            var controlId = typeof(IControl).GUID;
            if (driver.Activate(controlId, ClsctxAll, IntPtr.Zero, out control) != 0) return false;
            var property = new Property { Set = BluetoothAudio, Id = request, Flags = TypeGet };
            return ((IControl)control).KsProperty(property, (uint)Marshal.SizeOf<Property>(), IntPtr.Zero, 0, out _) == 0;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { return false; }
        finally
        {
            static void Release(object? com) { if (com != null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com); }
            Release(control);
            Release(driver);
            Release(connector);
            Release(topology);
            Release(endpoint);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Property { public Guid Set; public uint Id; public uint Flags; }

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
        [PreserveSig] int Activate(in Guid id, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out IConnector connector);
    }

    [ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConnector
    {
        [PreserveSig] int GetType(out int type);
        [PreserveSig] int GetDataFlow(out int flow);
        [PreserveSig] int ConnectTo(IConnector other);
        [PreserveSig] int Disconnect();
        [PreserveSig] int IsConnected(out int connected);
        [PreserveSig] int GetConnectedTo(out IConnector other);
        [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IControl
    {
        [PreserveSig] int KsProperty(in Property property, uint length, IntPtr data, uint dataLength, out uint returned);
    }
}
