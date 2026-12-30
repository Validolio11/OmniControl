using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Media;
using OmniControl.App.Views;
using OmniControl.Core.Models;
using OmniControl.Core.Plugins;

namespace OmniControl.App.ViewModels;

public sealed class RelayCommand(Action<object?> run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run(parameter);
}

/// <summary>Numbers for the processor and graphics card editors.</summary>
public enum Tone { Calm, Warm, Hot }

public sealed record ThermalView(double? Temp, double? Load, double? Power, IReadOnlyList<double?> Samples)
{
    public Tone Tone => Temp switch { >= 90 => Tone.Hot, >= 75 => Tone.Warm, _ => Tone.Calm };
    public string PeakText => Samples.Max() is double peak ? $"{peak:0}°" : "—";
    public string TempText => Temp is double t && double.IsFinite(t) ? $"{t:0}°" : "—";
    public string LoadText => Load is double l && double.IsFinite(l) ? $"{l:0}%" : "—";
    public string PowerText => Power is double p && double.IsFinite(p) ? $"{p:0}" : "—";
}

public sealed class AudioItem(AudioEndpointInfo info, MainViewModel owner) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id => info.Id;
    public string Name => info.Name;
    public bool IsCapture => info.IsCapture;
    public bool IsDefault => info.IsDefault;
    public bool IsMuted => info.IsMuted;
    public bool IsHeadphones => info.IsHeadphones;
    public bool IsReceiver => info.IsReceiver;

    // ===== Its place in the queue =====

    /// <summary>From 1.</summary>
    public int Place { get; set; }
    public bool IsFirst => Place <= 1;
    public bool IsLast { get; set; }
    /// <summary>False for a device that is only remembered.</summary>
    public bool IsHere { get; init; } = true;
    public bool IsHeadsetOff { get; set; }
    public bool IsAway => !IsHere || IsHeadsetOff;
    /// <summary>Stands in place of the slider.</summary>
    public string NoteText => IsHeadsetOff ? "Навушники вимкнено" : !IsHere ? "Не під’єднано" : info.IsVoiceCarrier ? "Передає програмам чистий голос" : "Передає звук еквалайзеру";

    /// <summary>Passes the sound to the equalizer or the voice to the programs, so its own level means nothing now.</summary>
    public bool IsCarrier => info.IsCarrier || info.IsVoiceCarrier;
    public Geometry Icon => Icons.Get(info.IsCapture ? "IMic" : "ISound");
    public Geometry MuteIcon => Icons.Get(info.IsMuted ? "IMuted" : info.IsCapture ? "IMic" : "ISound");

    /// <summary>The slider writes here, so a move reaches the device at once.</summary>
    public int Volume
    {
        get => info.VolumePercent;
        set
        {
            int next = Math.Clamp(value, 0, 100);
            if (next == info.VolumePercent) return;
            info.VolumePercent = next;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Volume)));
            owner.OnVolumeMoved(this);
        }
    }

    public bool HasBalance => info.Balance.HasValue;
    public int Balance
    {
        get => info.Balance ?? 0;
        set
        {
            // The middle is easy to miss with a slider.
            int next = Math.Abs(value) < 6 ? 0 : Math.Clamp(value, -100, 100);
            if (next == info.Balance) return;
            info.Balance = next;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Balance)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BalanceText)));
            owner.OnBalanceMoved(this);
        }
    }
    public string BalanceText => Balance switch { 0 => "центр", < 0 => $"ліворуч {-Balance}", _ => $"праворуч {Balance}" };
}

public sealed class DeviceItem(PeripheralDeviceInfo info, MainViewModel owner)
{
    public string Id => info.Id;
    public string Name => info.Name;
    public string Details => string.Join('\n', new[] { info.Name, info.Serves, info.VidPidHex, info.BatteryPercent is int p ? $"Заряд {p}%" : "" }.Where(t => t.Length > 0));
    public Geometry Icon => Icons.For(info.Category);
    public bool IsHeadset => info.Category.StartsWith("Гарнітура", StringComparison.Ordinal);
    public bool HasBattery => info.BatteryPercent.HasValue;
    public int? BatteryPercent => info.BatteryPercent;
    public ICommand Diagnose { get; } = new RelayCommand(async _ => await owner.RunPeripheralDiagnosticsAsync(info.Id));
}

/// <summary>A device with lighting. Only the marked ones take the next colour.</summary>
public sealed class LightZone(RgbZoneInfo info, bool isOn, LightState? applied, bool isLit) : Observable
{
    /// <summary>The own switch of the device. A dark one stays dark whatever the others do.</summary>
    public bool IsLit => isLit;
    public Geometry Icon => Icons.For(Info.Name);
    public RgbZoneInfo Info { get; } = info;
    public string Id => Info.Id;
    public string Name => Info.Name;
    /// <summary>Devices do not tell their colour, so it is shown only after it was set here.</summary>
    public bool IsKnown => applied != null;
    public System.Windows.Media.Brush Colours { get; } = applied is null ? System.Windows.Media.Brushes.Black : LightStrip.Of(LightLook.Split((applied.Look ?? LightLook.For(applied.Effect)).Palette, applied.Hex));
    public string EffectName => applied is null ? Name : $"{Name} · {LightOption.For(applied.Effect).Name}" +
        (Info.SupportsSoftwareEffects && LightingPattern.IsAnimated(applied.Effect) ? $" · {LightOption.FormatSpeed(applied.Speed)}" : "");
    public bool Supports(RgbEffectMode effect) => Info.SupportsSoftwareEffects || !LightingPattern.IsSoftware(effect);
    public bool IsDark => !isLit || applied is { Effect: RgbEffectMode.Off } or { Brightness: 0 };
    private bool _isOn = isOn;
    public bool IsOn { get => _isOn; set { _isOn = value; Changed(); } }
}

public sealed class ModuleItem(IHardwarePlugin plugin, MainViewModel owner) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name => plugin.Id switch
    {
        "gigabyte.wmi" => "GIGABYTE / AORUS",
        "hardware.generic" => "Датчики",
        "peripherals.universal" => "USB і Bluetooth",
        "audio.wasapi" => "Звук",
        "rgb.openrgb" => "OpenRGB",
        "rgb.hid" => "Підсвітка USB",
        "drivers.windows" => "Драйвери",
        _ => plugin.Name
    };
    public Geometry Icon => Icons.Get(plugin.Id switch
    {
        "gigabyte.wmi" => "ILaptop",
        "hardware.generic" => "ICpu",
        "peripherals.universal" => "IUsb",
        "audio.wasapi" => "ISound",
        "rgb.openrgb" or "rgb.hid" => "ILight",
        "drivers.windows" => "IDrive",
        _ => "IOverview"
    });
    public string Details => $"{plugin.Description}\n{plugin.StatusMessage}";
    public bool IsMissing => !plugin.IsSupported;
    public bool IsEnabled
    {
        get => plugin.IsEnabled;
        set => _ = ToggleAsync(value);
    }

    private async Task ToggleAsync(bool value)
    {
        await owner.TogglePluginAsync(plugin.Id, value);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
    }
}
