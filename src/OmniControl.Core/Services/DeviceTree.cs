using System.Runtime.InteropServices;
using System.Text;

namespace OmniControl.Core.Services;

/// <summary>A property of a device in the Windows device tree.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly struct DeviceProperty(string set, uint id)
{
    private readonly Guid _set = new(set);
    private readonly uint _id = id;

    private const string Device = "a45c254e-df1c-4efd-8020-67d146a850e0", Driver = "a8b865dd-2e3d-4094-ad97-e593a70c75d6";
    public static readonly DeviceProperty Description = new(Device, 2), HardwareIds = new(Device, 3), Class = new(Device, 9),
        Manufacturer = new(Device, 13), FriendlyName = new(Device, 14);
    public static readonly DeviceProperty DriverDate = new(Driver, 2), DriverVersion = new(Driver, 3), DriverProvider = new(Driver, 9);
    public static readonly DeviceProperty Power = new(Device, 32);
    public static readonly DeviceProperty IsConnected = new("83da6326-97a6-4088-9453-a1923f573b29", 15);
    public static readonly DeviceProperty BluetoothBattery = new("104ea319-6ee2-4701-bd47-8ddbf425bbe5", 2);
}

/// <summary>One present device. Reads straight from the configuration manager: seconds faster than the same query over WMI.</summary>
public sealed class DeviceNode
{
    private const uint HasProblemFlag = 0x400, DisabledByUser = 22;
    private readonly uint _node;

    private DeviceNode(string id, uint node) => (Id, _node) = (id, node);

    public string Id { get; }
    public string? Name => Text(DeviceProperty.FriendlyName) ?? Text(DeviceProperty.Description);

    /// <summary>The device does not work. A device the user switched off on purpose is not a problem.</summary>
    public bool HasProblem
        => CM_Get_DevNode_Status(out uint status, out uint problem, _node, 0) == 0 && (status & HasProblemFlag) != 0 && problem != DisabledByUser;

    public static IEnumerable<DeviceNode> Present()
    {
        const uint presentOnly = 0x100;
        char[] list;
        do
        {
            if (CM_Get_Device_ID_List_SizeW(out uint size, null, presentOnly) != 0) yield break;
            list = new char[size];
        } while (CM_Get_Device_ID_ListW(null, list, (uint)list.Length, presentOnly) == BufferTooSmall);

        foreach (var id in new string(list).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            if (CM_Locate_DevNodeW(out uint node, id, 0) == 0)
                yield return new DeviceNode(id, node);
    }

    /// <summary>An NVIDIA graphics card is among the devices. Without power it is not.</summary>
    public static bool HasNvidia() => Nvidia() != null;
    public static DeviceNode? Nvidia() => Present().FirstOrDefault(n => n.Id.StartsWith(@"PCI\VEN_10DE", StringComparison.OrdinalIgnoreCase) && n.Text(DeviceProperty.Class) == "Display");

    public string? Text(DeviceProperty property)
        => Read(property) is { Length: > 2 } data ? Encoding.Unicode.GetString(data).Split('\0')[0].Trim() is { Length: > 0 } text ? text : null : null;

    public byte? Byte(DeviceProperty property) => Read(property) is { Length: >= 1 } data ? data[0] : null;

    public DateTime? Date(DeviceProperty property)
        => Read(property) is { Length: 8 } data && BitConverter.ToInt64(data) is > 0 and var ticks ? DateTime.FromFileTimeUtc(ticks) : null;

    /// <summary>In D3, the deepest sleep. CM_POWER_DATA begins with its size and the most recent state, where 4 is D3.</summary>
    public bool IsAsleep => Read(DeviceProperty.Power) is { Length: >= 8 } data && BitConverter.ToInt32(data, 4) == 4;

    private byte[]? Read(DeviceProperty property)
    {
        uint size = 0;
        if (CM_Get_DevNode_PropertyW(_node, in property, out _, null, ref size, 0) != BufferTooSmall || size == 0) return null;
        var data = new byte[size];
        return CM_Get_DevNode_PropertyW(_node, in property, out _, data, ref size, 0) == 0 ? data : null;
    }

    private const uint BufferTooSmall = 0x1A;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint length, string? filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string? filter, [Out] char[] buffer, uint length, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(uint node, in DeviceProperty key, out uint type, [Out] byte[]? buffer, ref uint size, uint flags);
}
