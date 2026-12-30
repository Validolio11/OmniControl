namespace OmniControl.Core.Models;

public enum PeripheralConnectionType
{
    UsbWired,
    WirelessDongle,
    Bluetooth,
    Integrated
}

public sealed class PeripheralDeviceInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Vendor { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public int VendorId { get; set; }
    public int ProductId { get; set; }
    public string VidPidHex => VendorId > 0 ? $"{VendorId:X4}:{ProductId:X4}" : "Bluetooth";
    public PeripheralConnectionType ConnectionType { get; set; }
    public int? BatteryPercent { get; set; }
    public string Status { get; set; } = "Підключено";
    public string Capabilities { get; set; } = string.Empty;
    /// <summary>What works through it, when it is a receiver.</summary>
    public string Serves { get; set; } = string.Empty;
    public string? HidPath { get; set; }
}

public sealed class AudioEndpointInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsCapture { get; set; }
    public bool IsDefault { get; set; }
    public int VolumePercent { get; set; }
    public bool IsMuted { get; set; }
    /// <summary>From -100 (left) to 100 (right). Null when the device has no two sides.</summary>
    public int? Balance { get; set; }
    public bool IsHeadphones { get; set; }
    public bool IsDisplay { get; set; }
    /// <summary>Stays in Windows also when the headset itself is switched off.</summary>
    public bool IsReceiver { get; set; }
    /// <summary>The muted output the equalizer takes the sound from.</summary>
    public bool IsCarrier { get; set; }
    /// <summary>The muted output that carries the cleaned voice to the programs.</summary>
    public bool IsVoiceCarrier { get; set; }
}

public sealed class AudioEqPreset
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public double[] BandGainsDb { get; set; } = Array.Empty<double>();
}
