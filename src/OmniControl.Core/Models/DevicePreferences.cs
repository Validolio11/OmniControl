namespace OmniControl.Core.Models;

// Numeric values are part of settings.json. No input events are persisted.
public enum Gesture { Back, Forward, Middle, Louder, Quieter, Mute, Previous, Next, Play }
public enum GestureAction { Standard, Precision, Play, Next, Previous, Louder, Quieter, Mute, Microphone, Back, Forward, Ignore }
public enum KeyResponse { None, Wave, Glow }
public enum NovaLink { None, Bluetooth, Usb }

public sealed class DevicePreferences
{
    public bool IdleLights { get; set; }
    public int IdleMinutes { get; set; } = 2;
    public bool FlashCharge { get; set; }
    public int FlashThreshold { get; set; } = 30;
    public bool ChargeNotified { get; set; }
    public KeyResponse Response { get; set; }
    public int FadeMs { get; set; } = 900;
    public bool FollowMouse { get; set; }
    public int PrecisionSpeed { get; set; } = 4;
    public Dictionary<Gesture, GestureAction> Actions { get; set; } = new();

    public bool NovaProfiles { get; set; }
    public string BluetoothEq { get; set; } = "music";
    public string UsbEq { get; set; } = "fps";
    public int BluetoothMax { get; set; } = 100;
    public int UsbMax { get; set; } = 100;

    public string Preset(NovaLink link, string fallback) => (NovaProfiles, link) switch
    {
        (true, NovaLink.Bluetooth) => BluetoothEq,
        (true, NovaLink.Usb) => UsbEq,
        _ => fallback
    };

    public int Ceiling(NovaLink link) => !NovaProfiles ? 100 : link switch
    {
        NovaLink.Bluetooth => Math.Clamp(BluetoothMax, 5, 100),
        NovaLink.Usb => Math.Clamp(UsbMax, 5, 100),
        _ => 100
    };

    // Persist the latch through restarts. A fluctuating percentage near the
    // threshold, or a sleeping keyboard, must not re-arm the warning.
    public bool CheckBattery(int? percent, bool canFlash)
    {
        if (!FlashCharge || percent is not (>= 1 and <= 100)) return false;
        int threshold = Math.Clamp(FlashThreshold, 10, 60);
        if (percent >= threshold + 5) ChargeNotified = false;
        if (!canFlash || ChargeNotified || percent > threshold) return false;
        return ChargeNotified = true;
    }
}
