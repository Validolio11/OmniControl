using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>Tells when a sound device comes, goes or becomes the main one. Windows calls from a thread of its own.</summary>
public sealed class SoundWatch : IMMNotificationClient, IDisposable
{
    private readonly MMDeviceEnumerator _devices = new();
    private readonly Action<bool> _changed;

    /// <param name="changed">True when a device came or went, false when only another one became the main one.</param>
    public SoundWatch(Action<bool> changed)
    {
        _changed = changed;
        _devices.RegisterEndpointNotificationCallback(this);
    }

    void IMMNotificationClient.OnDeviceStateChanged(string deviceId, DeviceState newState) => _changed(true);
    void IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId) => _changed(true);
    void IMMNotificationClient.OnDeviceRemoved(string deviceId) => _changed(true);
    void IMMNotificationClient.OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) { if (role == Role.Multimedia) _changed(false); }
    void IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    public void Dispose()
    {
        try { _devices.UnregisterEndpointNotificationCallback(this); } catch (System.Runtime.InteropServices.COMException) { }
        _devices.Dispose();
    }
}
