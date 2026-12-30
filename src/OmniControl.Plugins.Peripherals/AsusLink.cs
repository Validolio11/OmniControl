using HidSharp;

namespace OmniControl.Plugins.Peripherals;

/// <summary>Questions and answers with an ASUS ROG device, by wire or through the ROG Omni receiver.</summary>
internal sealed class AsusLink(HidStream stream, byte report, int length)
{
    public const int VendorId = 0x0B05;
    /// <summary>One talk at a time: the mouse and the keyboard share the receiver.</summary>
    public static readonly object Gate = new();

    public static IEnumerable<HidDevice> Find(uint usage, int? product = null)
        => DeviceList.Local.GetHidDevices(VendorId, product).Where(d =>
        {
            try
            {
                return d.GetMaxOutputReportLength() >= 64 && d.GetMaxInputReportLength() >= 64
                    && d.GetReportDescriptor().DeviceItems.Any(i => i.Usages.GetAllValues().Contains(usage));
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException) { return false; }
        });

    public static T? Open<T>(HidDevice device, Func<AsusLink, T?> use)
    {
        try
        {
            byte report = device.GetReportDescriptor().OutputReports.First().ReportID;
            if (!device.TryOpen(out var stream)) return default;
            using (stream)
            {
                stream.ReadTimeout = 250;
                stream.WriteTimeout = 500;
                return use(new AsusLink(stream, report, device.GetMaxOutputReportLength()));
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException) { return default; }
    }

    /// <summary>Sends a command and returns the reply to it, or null when the device sleeps or refuses.</summary>
    public byte[]? Ask(params byte[] command)
    {
        var packet = new byte[length];
        packet[0] = report;
        command.CopyTo(packet, 1);
        try
        {
            stream.Write(packet);
            // Other programs may talk to the same device, so skip replies that are not ours.
            for (int i = 0; i < 4; i++)
            {
                var reply = stream.Read();
                if (reply.Length < 20) continue;
                if (reply[1] == 0xFF && reply[2] == 0xAA) return null;
                if (reply[1] == command[0] && reply[2] == command[1]) return reply[1..];
            }
        }
        catch (TimeoutException) { }
        return null;
    }
}

/// <summary>A device behind the receiver.</summary>
public sealed record AsusPairedDevice(string Name, bool IsKeyboard, int Model);

/// <summary>What is paired with the ROG Omni receiver. It answers even while the devices sleep.</summary>
public static class AsusPaired
{
    private static readonly Dictionary<int, string> Keyboards = new() { [0x1B06] = "Falchion RX LP" };
    private static readonly Dictionary<int, string> Mice = new() { [0x1B18] = "Keris II Ace", [0x1B1A] = "Keris II Ace" };

    /// <summary>Names of the models this program knows; null for others and without a receiver.</summary>
    public static (string? Keyboard, string? Mouse) Names() => NamesOf(List());

    public static bool IsReceiverHere => DeviceList.Local.GetHidDevices(AsusLink.VendorId, AsusReceiver.ProductId).Any();

    /// <summary>Everything the receiver serves at once, in its own order.</summary>
    public static IReadOnlyList<AsusPairedDevice> List() => ReadList() ?? Array.Empty<AsusPairedDevice>();

    /// <summary>An empty reply is different from an unreachable receiver.</summary>
    public static IReadOnlyList<AsusPairedDevice>? ReadList()
    {
        lock (AsusLink.Gate)
        {
            foreach (var device in DeviceList.Local.GetHidDevices(AsusLink.VendorId, AsusReceiver.ProductId).Where(IsList))
                if (AsusLink.Open(device, link => link.Ask(0xA0, 0)) is { Length: >= 8 } reply) return Parse(reply);
            return null;
        }
    }

    // The receiver has three such interfaces; the first report number belongs to the receiver itself.
    private static bool IsList(HidDevice device)
    {
        try { return device.GetMaxOutputReportLength() >= 64 && device.GetReportDescriptor().OutputReports.FirstOrDefault()?.ReportID == 1; }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException) { return false; }
    }

    private static (string? Keyboard, string? Mouse) NamesOf(IReadOnlyList<AsusPairedDevice> devices)
        => (devices.FirstOrDefault(d => Keyboards.ContainsKey(d.Model))?.Name, devices.FirstOrDefault(d => Mice.ContainsKey(d.Model))?.Name);

    /// <summary>Four bytes for each device: its model, and the channel it talks on, 2 for keyboards and 3 for mice.</summary>
    public static IReadOnlyList<AsusPairedDevice> Parse(ReadOnlySpan<byte> reply)
    {
        var found = new List<AsusPairedDevice>();
        for (int at = 4; at + 3 < reply.Length; at += 4)
        {
            int model = reply[at] | reply[at + 1] << 8;
            if (model == 0) break;
            bool isKeyboard = reply[at + 2] == 2;
            found.Add(new AsusPairedDevice(Keyboards.GetValueOrDefault(model) ?? Mice.GetValueOrDefault(model) ?? (isKeyboard ? "Клавіатура ROG" : "Миша ROG"), isKeyboard, model));
        }
        return found;
    }
}
