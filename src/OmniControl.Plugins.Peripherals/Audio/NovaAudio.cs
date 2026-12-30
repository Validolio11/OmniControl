using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using OmniControl.Core.Models;

namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>Windows endpoint settings. Never use the presence of a USB dongle to guess where sound goes.</summary>
public static class NovaAudio
{
    public static NovaLink Identify(string? name, string? bus)
    {
        if (name == null || bus == null) return NovaLink.None;
        bool nova5x = name.Contains("Arctis Nova 5X", StringComparison.OrdinalIgnoreCase);
        if (nova5x && bus.StartsWith("BTH", StringComparison.OrdinalIgnoreCase)) return NovaLink.Bluetooth;
        // The dongle may omit the X on its Windows audio endpoint.
        return bus.StartsWith("USB", StringComparison.OrdinalIgnoreCase) && (nova5x ||
            name.TrimEnd(')', ' ').EndsWith("Arctis Nova 5", StringComparison.OrdinalIgnoreCase)) ? NovaLink.Usb : NovaLink.None;
    }

    public static (NovaLink Link, bool Lowered) Check(string? heard, int bluetoothMax, int usbMax)
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            string? id = heard ?? DefaultOutput.Get(devices, DataFlow.Render);
            if (id == null) return default;
            var link = Identify(EndpointFacts.Name(id), EndpointFacts.Bus(id));
            if (link == NovaLink.None) return default;
            using var endpoint = devices.GetDevice(id);
            if (endpoint.State != DeviceState.Active) return default;
            int max = link == NovaLink.Bluetooth ? bluetoothMax : usbMax;
            if (max is >= 5 and < 100)
            {
                var volume = endpoint.AudioEndpointVolume;
                if (volume.MasterVolumeLevelScalar > max / 100f + 0.005f)
                {
                    volume.MasterVolumeLevelScalar = max / 100f;
                    return (link, true);
                }
            }
            return (link, false);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or InvalidOperationException) { return default; }
    }

    /// <param name="microphoneId">The real one when programs get a cleaned one.</param>
    public static bool? ToggleMic(string? microphoneId = null)
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            string? id = microphoneId ?? DefaultOutput.Get(devices, DataFlow.Capture);
            if (id == null) return null;
            using var mic = devices.GetDevice(id);
            return mic.AudioEndpointVolume.Mute = !mic.AudioEndpointVolume.Mute;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException) { return null; }
    }
}
