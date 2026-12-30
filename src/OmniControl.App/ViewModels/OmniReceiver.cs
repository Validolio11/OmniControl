using System.Windows.Media;
using OmniControl.App.Views;
using OmniControl.Plugins.Peripherals;

namespace OmniControl.App.ViewModels;

/// <summary>One of the devices that share the ROG Omni receiver.</summary>
public sealed class OmniDevice(AsusPairedDevice device, int? battery)
{
    public string Name => device.Name;
    /// <summary>The page of the device.</summary>
    public string View => device.IsKeyboard ? "keyboard" : "mouse";
    public Geometry Icon => Icons.Get(device.IsKeyboard ? "IKeyboard" : "IMouse");
    public int? Battery => battery;
    public bool HasBattery => battery.HasValue;
    /// <summary>A device that does not answer is asleep or switched off; the receiver cannot tell which.</summary>
    public string State => battery is int p ? $"{p}%" : "не відповідає";
}

/// <summary>The ROG Omni receiver: one USB port for a keyboard and a mouse at once.</summary>
public sealed class OmniReceiver : Observable
{
    public bool IsHere { get; private set; }
    public IReadOnlyList<OmniDevice> Devices { get; private set; } = Array.Empty<OmniDevice>();
    public bool HasBooster { get; private set; }
    /// <summary>What is seen at the USB port: the receiver itself sits in the booster.</summary>
    public string LooksLike => HasBooster ? "ROG Polling Rate Booster" : "ROG Omni";
    public string BoosterText => HasBooster ? "Під’єднано" : "Немає";
    public string LimitText => HasBooster ? "8000 Гц" : "1000 Гц";
    public string KeyboardSlot => Slot("keyboard");
    public string MouseSlot => Slot("mouse");
    private bool _read;
    public string Capacity => !IsHere ? "Приймач не знайдено" : !_read ? "Приймач не відповів" : $"Зайнято {Devices.Count} з 2 місць";
    public string PairHint => !IsHere ? "Під’єднайте ROG Omni й оновіть список." :
        !_read ? "Оновіть список, щоб перевірити обидва місця." :
        Devices.Count >= 2 ? "Обидва місця зайняті. Щоб замінити пристрій, спочатку розірвіть його пару в ASUS." :
        "В ASUS виберіть «Add a Device» для вільного місця та дотримуйтесь підказок.";
    private string Slot(string view) => Devices.FirstOrDefault(d => d.View == view) is { } d
        ? $"{d.Name}  ·  {d.State}" : IsHere && _read ? "Вільне місце" : "Немає даних";

    public async Task RefreshAsync(MouseSettings mouse, KeyboardSettings keyboard)
    {
        var (isHere, paired) = await Task.Run(() => (AsusPaired.IsReceiverHere, AsusPaired.ReadList()));
        (IsHere, HasBooster) = (isHere, mouse.HasBooster);
        _read = paired != null;
        Devices = paired?.Select(d => new OmniDevice(d, d.IsKeyboard ? keyboard.Battery : mouse.Battery)).ToArray() ?? [];
        Changed(string.Empty);
    }
}

/// <summary>Photos of the devices this program knows. Others keep their drawing.</summary>
public static class DevicePhotos
{
    private static readonly (string Part, string File)[] Known = { ("Keris II Ace", "keris"), ("Falchion RX", "falchion"), ("Nova 5", "nova5"), ("Polling Rate Booster", "booster") };

    public static string? For(string name)
        => Known.FirstOrDefault(k => name.Contains(k.Part, StringComparison.OrdinalIgnoreCase)).File is { } file
            ? $"pack://application:,,,/OmniControl;component/Assets/Devices/{file}.png" : null;
}
