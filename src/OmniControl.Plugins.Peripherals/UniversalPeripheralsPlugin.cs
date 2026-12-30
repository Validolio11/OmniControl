using System.Text;
using HidSharp;
using OmniControl.Core.Models;
using OmniControl.Core.Plugins;
using OmniControl.Core.Services;

namespace OmniControl.Plugins.Peripherals;

/// <summary>
/// Finds connected USB HID and Bluetooth devices: ASUS ROG (incl. ROG Omni Receiver 0B05:1ACE), SteelSeries (1038 / BT Arctis Nova 5X),
/// Gigabyte (0414), Logitech (046D), Razer (1532), Corsair (1B1C), and HyperX (0951/03F0).
/// </summary>
public sealed class UniversalPeripheralsPlugin : IPeripheralPlugin
{
    private static readonly Dictionary<int, string> KnownVendors = new()
    {
        [0x0B05] = "ASUS ROG",
        [0x1038] = "SteelSeries",
        [0x0414] = "GIGABYTE / AORUS",
        [0x046D] = "Logitech",
        [0x1532] = "Razer",
        [0x1B1C] = "Corsair",
        [0x0951] = "HyperX",
        [0x3434] = "Keychron",
        [0x31E3] = "Wooting"
    };

    private List<PeripheralDeviceInfo> _cachedDevices = new();

    public string Id => "peripherals.universal";
    public string Name => "USB HID & Bluetooth Peripherals Hub";
    public string Description => "Автовизначення периферії (ASUS ROG Omni, SteelSeries Arctis/Rival, Gigabyte, Logitech, Razer), рівень заряду Bluetooth та HID-діагностика.";
    public string Version => "1.0.0";
    public bool RequiresElevation => false;
    public bool IsSupported => true;
    public bool IsEnabled { get; set; } = true;
    public string StatusMessage { get; private set; } = "Очікування сканування";

    public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public async Task<IReadOnlyList<PeripheralDeviceInfo>> ScanPeripheralsAsync(CancellationToken cancellationToken = default)
    {
        if (!IsEnabled) return Array.Empty<PeripheralDeviceInfo>();
        return await Task.Run(() =>
        {
            var results = new List<PeripheralDeviceInfo>();
            string? problem = null;
            var seenVidPid = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Scan USB HID gaming devices via HidSharp
            try
            {
                var hidDevices = DeviceList.Local.GetHidDevices().ToList();
                var grouped = hidDevices
                    .Where(d => KnownVendors.ContainsKey(d.VendorID))
                    .GroupBy(d => (d.VendorID, d.ProductID));

                foreach (var group in grouped)
                {
                    var key = $"{group.Key.VendorID:X4}:{group.Key.ProductID:X4}";
                    if (!seenVidPid.Add(key)) continue;

                    static int ReportWeight(HidDevice d)
                    {
                        try { return d.GetMaxFeatureReportLength() + d.GetMaxOutputReportLength(); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return -1; }
                    }
                    var representative = group
                        .OrderByDescending(ReportWeight)
                        .First();

                    string vendor = KnownVendors[group.Key.VendorID];
                    string name = TryGetFriendlyName(representative, vendor, group.Key.VendorID, group.Key.ProductID);
                    var (category, conn) = ClassifyHidDevice(group.Key.VendorID, group.Key.ProductID, name);

                    results.Add(new PeripheralDeviceInfo
                    {
                        Id = $"hid_{key}",
                        Name = name,
                        Vendor = vendor,
                        Category = category,
                        VendorId = group.Key.VendorID,
                        ProductId = group.Key.ProductID,
                        ConnectionType = conn,
                        Serves = group.Key is (0x0B05, AsusReceiver.ProductId) ? string.Join(" + ", AsusPaired.List().Select(d => d.Name)) : "",
                        Capabilities = $"HID-інтерфейсів: {group.Count()}",
                        HidPath = representative.DevicePath
                    });
                }
            }
            catch (Exception ex)
            {
                problem = ex.Message;
            }

            // 2. Scan Bluetooth peripherals (e.g. SteelSeries Arctis Nova 5X, BT mice/keyboards)
            ScanBluetoothDevices(results);

            _cachedDevices = results;
            StatusMessage = problem == null ? $"Активно (знайдено пристроїв: {results.Count})" : $"Помилка HID-сканування: {problem}";
            return (IReadOnlyList<PeripheralDeviceInfo>)results;
        }, cancellationToken);
    }

    private static string TryGetFriendlyName(HidDevice dev, string vendor, int vid, int pid)
    {
        if (vid == 0x0B05 && pid == 0x1ACE) return "ROG Omni";
        if (vid == 0x0414 && (pid == 0x8005 || pid == 0x8012)) return pid == 0x8005 ? "Клавіатура AORUS" : "Підсвітка AORUS";

        try
        {
            var prod = dev.GetProductName();
            if (!string.IsNullOrWhiteSpace(prod))
                return prod.Trim();
        }
        catch { }

        try
        {
            var friendly = dev.GetFriendlyName();
            if (!string.IsNullOrWhiteSpace(friendly))
                return friendly.Trim();
        }
        catch { }

        return $"{vendor} HID Device ({vid:X4}:{pid:X4})";
    }

    private static (string Category, PeripheralConnectionType Conn) ClassifyHidDevice(int vid, int pid, string name)
    {
        bool Has(params string[] parts) => parts.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));
        if (vid == 0x0B05 && pid == 0x1ACE) return ("Ресивер миші й клавіатури", PeripheralConnectionType.WirelessDongle);
        if (vid == 0x0414) return (pid == 0x8005 ? "Клавіатура" : "Корпус", PeripheralConnectionType.Integrated);
        if (Has("headset", "arctis", "nova", "audio")) return ("Гарнітура", PeripheralConnectionType.WirelessDongle);
        if (Has("mouse", "rival", "aerox", "harpe", "keris")) return ("Миша", PeripheralConnectionType.UsbWired);
        if (Has("keyboard", "apex", "azoth", "falchion")) return ("Клавіатура", PeripheralConnectionType.UsbWired);
        return ("Периферія", PeripheralConnectionType.UsbWired);
    }

    private static void ScanBluetoothDevices(List<PeripheralDeviceInfo> results)
    {
        var bluetooth = DeviceNode.Present().Where(n => n.Id.StartsWith("BTH", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var node in bluetooth.Where(n => n.Id.StartsWith(@"BTHENUM\DEV_", StringComparison.OrdinalIgnoreCase) || n.Id.StartsWith(@"BTHLE\DEV_", StringComparison.OrdinalIgnoreCase)))
        {
            // Paired devices stay in the tree while they are away.
            if (node.Name is not { } name || node.Byte(DeviceProperty.IsConnected) is null or 0 || results.Any(r => r.Name == name)) continue;

            // Windows keeps the charge on one of the profile nodes that carry the same address.
            string address = node.Id.Split('\\').ElementAtOrDefault(1) is { Length: > 4 } part ? part[4..] : "";
            int? battery = address.Length == 0 ? null : bluetooth.Where(n => n.Id.Contains(address, StringComparison.OrdinalIgnoreCase))
                .Select(n => n.Byte(DeviceProperty.BluetoothBattery)).FirstOrDefault(b => b is <= 100);
            bool isAudio = new[] { "Arctis", "Nova", "Head", "Buds", "Pods", "Sony" }.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));

            // The input services of classic Bluetooth and of Bluetooth LE.
            bool isInput = address.Length > 0 && bluetooth.Any(n => n.Id.Contains(address, StringComparison.OrdinalIgnoreCase)
                && (n.Id.Contains("{00001124-", StringComparison.OrdinalIgnoreCase) || n.Id.Contains("{00001812-", StringComparison.OrdinalIgnoreCase)));

            results.Add(new PeripheralDeviceInfo
            {
                Id = $"bt_{node.Id}",
                Name = name,
                Vendor = DetectVendorFromName(name),
                Category = isAudio ? "Гарнітура (Bluetooth)" : isInput ? "Миша / клавіатура (Bluetooth)" : "Bluetooth-пристрій",
                ConnectionType = PeripheralConnectionType.Bluetooth,
                BatteryPercent = battery
            });
        }
    }

    private static string DetectVendorFromName(string name)
    {
        if (name.Contains("SteelSeries", StringComparison.OrdinalIgnoreCase) || name.Contains("Arctis", StringComparison.OrdinalIgnoreCase))
            return "SteelSeries";
        if (name.Contains("ROG", StringComparison.OrdinalIgnoreCase) || name.Contains("ASUS", StringComparison.OrdinalIgnoreCase))
            return "ASUS ROG";
        if (name.Contains("Logitech", StringComparison.OrdinalIgnoreCase) || name.Contains("MX ", StringComparison.OrdinalIgnoreCase))
            return "Logitech";
        if (name.Contains("Razer", StringComparison.OrdinalIgnoreCase))
            return "Razer";
        return "Bluetooth";
    }

    public async Task<string> RunDiagnosticsAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        var dev = _cachedDevices.FirstOrDefault(d => d.Id == deviceId);
        if (dev == null) return "Пристрій не знайдено.";

        return await Task.Run(() =>
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Пристрій: {dev.Name}");
            sb.AppendLine($"Виробник: {dev.Vendor} | ID: {dev.VidPidHex} | Тип: {dev.ConnectionType}");

            if (dev.VendorId > 0)
            {
                var interfaces = DeviceList.Local.GetHidDevices(dev.VendorId, dev.ProductId).ToList();
                sb.AppendLine($"Знайдено HID-інтерфейсів: {interfaces.Count}");
                foreach (var iface in interfaces)
                {
                    try
                    {
                        sb.AppendLine($"  • In:{iface.GetMaxInputReportLength()}B Out:{iface.GetMaxOutputReportLength()}B Feat:{iface.GetMaxFeatureReportLength()}B | {iface.DevicePath}");
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                    {
                        sb.AppendLine($"  • Недоступно ({ex.Message}) | {iface.DevicePath}");
                    }
                }
            }
            else
            {
                sb.AppendLine($"Bluetooth статус: {dev.Status}");
                sb.AppendLine($"Заряд батареї: {(dev.BatteryPercent.HasValue ? $"{dev.BatteryPercent}%" : "Не передається профілем HFP/GATT")}");
            }

            return sb.ToString();
        }, cancellationToken);
    }

    public void Dispose() { }
}
