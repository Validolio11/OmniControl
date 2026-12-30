using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace OmniControl.Plugins.Peripherals.Audio;

public enum EqualizerState { Off, On, NeedsSecondOutput, Failed }

/// <summary>
/// System-wide equalizer without a driver. Windows plays into a second output (the carrier); the sound is taken
/// from there, processed and played on the output the user listens to (the target).
///
/// The carrier has to be silent. A monitor can turn its own speakers down, and then the carrier simply copies the
/// volume of the target, so the icon, slider and keys of Windows show the truth. Any other carrier has to be
/// muted in Windows, which shows as a crossed-out icon. (Windows ties the Console and Multimedia defaults
/// together, so the icon cannot be left on the target.)
/// </summary>
public sealed class Equalizer : IMMNotificationClient, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly MMDeviceEnumerator _devices = new();
    private readonly System.Threading.Timer _recheck, _volume;
    private AudioPump? _pump;
    private AudioRoute? _route;
    private MMDevice? _carrier, _target;
    private int _isVolumeWaiting;
    private Process? _guard;
    private double[] _gains = new double[EqFilter.BandsHz.Length];
    private bool _wanted, _disposed;
    private string? _chosen;

    public Equalizer()
    {
        _recheck = new System.Threading.Timer(_ => _ = RecheckAsync());
        _volume = new System.Threading.Timer(_ => PassVolumeOn());
        _devices.RegisterEndpointNotificationCallback(this);
    }

    public EqualizerState State { get; private set; }
    /// <summary>The output the user really hears, or null when the equalizer is off.</summary>
    public string? TargetId => _route?.TargetId;
    public string? CarrierId => _route?.CarrierId;
    /// <summary>An output with another task: no sound of the equalizer may get into it.</summary>
    public Func<string?>? Reserved { get; set; }
    /// <summary>The volume icon of Windows has to show a muted output while the equalizer works.</summary>
    public bool ShowsMuted => _route is { MonitorVolume: null };
    public int Dropouts => _pump?.Dropouts ?? 0;
    public bool IsPlaying => _pump?.IsPlaying == true;

    public event Action? Changed;

    public void SetGains(IReadOnlyList<double> gains)
    {
        _gains = gains.ToArray();
        _pump?.SetGains(_gains);
    }

    public Task<EqualizerState> TurnOnAsync() => Locked(async () =>
    {
        _wanted = true;
        if (State != EqualizerState.On) await RouteAsync(DefaultOutput.Get(_devices, DataFlow.Render));
    });

    public Task<EqualizerState> TurnOffAsync() => Locked(() =>
    {
        _wanted = false;
        Release(EqualizerState.Off);
        return Task.CompletedTask;
    });

    /// <summary>Moves the processed sound to another output.</summary>
    public Task<EqualizerState> ListenOnAsync(string targetId) => Locked(() => RouteAsync(targetId));

    private async Task<EqualizerState> Locked(Func<Task> action)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { if (!_disposed) await Task.Run(action).ConfigureAwait(false); }
        finally { _gate.Release(); }
        Changed?.Invoke();
        return State;
    }

    private async Task RouteAsync(string? targetId)
    {
        if (targetId == null || Carrier(targetId) is not { } carrierId)
        {
            Release(EqualizerState.NeedsSecondOutput);
            // The one output that is left still has to become the default one.
            if (targetId != null) DefaultOutput.Set(targetId);
            return;
        }

        StopPump();
        var old = _route;
        if (old != null && old.CarrierId != carrierId) { old.RestoreCarrier(_devices); old = null; }

        try
        {
            _carrier = _devices.GetDevice(carrierId);
            _target = _devices.GetDevice(targetId);
            var (volume, heard) = (_carrier.AudioEndpointVolume, _target.AudioEndpointVolume);
            // The name of the monitor stands before the name of the sound card.
            string name = AudioKind.NameOf(_carrier).Split(" (")[0];
            int? speakers = old?.MonitorVolume ?? (AudioKind.FormFactor(_carrier) == AudioKind.Display ? MonitorSpeakers.Get(name) : null);
            _route = new AudioRoute(targetId, carrierId, old?.CarrierVolume ?? volume.MasterVolumeLevelScalar, old?.CarrierMuted ?? volume.Mute,
                speakers == null ? null : name, speakers);
            _route.Save();
            if (_guard is not { HasExited: false })
            {
                _guard?.Dispose();
                _guard = AudioRoute.StartGuard();
            }

            if (speakers != null && !MonitorSpeakers.Set(name, 0))
            {
                _route = _route with { Monitor = null, MonitorVolume = null };
                _route.Save();
            }
            volume.Mute = ShowsMuted || heard.Mute;
            volume.MasterVolumeLevelScalar = ShowsMuted ? Math.Min(heard.MasterVolumeLevelScalar, CarrierTop) : heard.MasterVolumeLevelScalar;

            var pump = new AudioPump(carrierId, targetId, _gains);
            pump.Broken += () => Recheck(300);
            _pump = pump;
            await pump.StartAsync();
            if (!DefaultOutput.Set(carrierId)) throw new InvalidOperationException("Windows did not change the default output.");
            volume.OnVolumeNotification += OnCarrierVolume;
            heard.OnVolumeNotification += OnTargetVolume;
            State = EqualizerState.On;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or InvalidCastException or IOException or UnauthorizedAccessException)
        {
            Release(EqualizerState.Failed);
        }
    }

    private void Release(EqualizerState state)
    {
        if (_route is { } route)
        {
            // Detach from the volume before it is put back, or the change would be passed on.
            StopListening();
            route.Restore();
            AudioRoute.Forget();
        }
        _route = null;
        StopPump();
        State = state;
    }

    private void StopPump()
    {
        _pump?.Dispose();
        _pump = null;
        StopListening();
    }

    private void StopListening()
    {
        var (carrier, target) = (_carrier, _target);
        _carrier = _target = null;
        if (carrier != null)
        {
            try { carrier.AudioEndpointVolume.OnVolumeNotification -= OnCarrierVolume; }
            catch (System.Runtime.InteropServices.COMException) { }
            finally { carrier.Dispose(); }
        }
        if (target != null)
        {
            try { target.AudioEndpointVolume.OnVolumeNotification -= OnTargetVolume; }
            catch (System.Runtime.InteropServices.COMException) { }
            finally { target.Dispose(); }
        }
    }

    /// <summary>Picks a quiet second output. Displays come first: they add no sound effects of their own.</summary>
    private string? Carrier(string targetId)
    {
        string? best = null, reserved = Reserved?.Invoke();
        int bestRank = int.MaxValue;
        foreach (var device in _devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            using (device)
            {
                if (device.ID == targetId || device.ID == reserved || AudioKind.IsBluetooth(device)) continue;
                int rank = AudioKind.NameOf(device).Contains("virtual", StringComparison.OrdinalIgnoreCase) ? 0
                    : AudioKind.FormFactor(device) is AudioKind.Display or AudioKind.Spdif or AudioKind.OtherDigital ? 1 : 2;
                if (rank < bestRank) (best, bestRank) = (device.ID, rank);
            }
        return best;
    }

    // ===== The volume of Windows belongs to the default output, which is the silent one =====

    /// <summary>The silent output never stands at full level, so that "louder" is always seen as a change.</summary>
    public const float CarrierTop = 0.98f;

    // One key press arrives as several messages in any order, so they are judged together a moment later.
    // The timer is not pushed back by the next message, or a slider would do nothing until it stops.
    private void OnCarrierVolume(AudioVolumeNotificationData data)
    {
        if (!_disposed && Interlocked.Exchange(ref _isVolumeWaiting, 1) == 0)
            try { _volume.Change(40, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    /// <summary>The volume was changed on the headset itself or in this program.</summary>
    private void OnTargetVolume(AudioVolumeNotificationData data) => Task.Run(() =>
    {
        if (_carrier is not { } carrier || _target is not { } target) return;
        try
        {
            Copy(target.AudioEndpointVolume, carrier.AudioEndpointVolume, ShowsMuted);
            Changed?.Invoke();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
    });

    private static bool Copy(AudioEndpointVolume from, AudioEndpointVolume to, bool onlyLevel)
    {
        bool changed = false;
        float level = onlyLevel ? Math.Min(from.MasterVolumeLevelScalar, CarrierTop) : from.MasterVolumeLevelScalar;
        if (Math.Abs(to.MasterVolumeLevelScalar - level) > 0.004f) { to.MasterVolumeLevelScalar = level; changed = true; }
        if (!onlyLevel && to.Mute != from.Mute) { to.Mute = from.Mute; changed = true; }
        return changed;
    }

    /// <summary>What a key press on the silent output means for the one the user hears.</summary>
    public static (float Volume, bool Muted) AfterKey(float heard, bool heardMuted, float carrier, bool carrierMuted)
    {
        if (Math.Abs(Math.Min(heard, CarrierTop) - carrier) > 0.004f) return (carrier, heardMuted && carrierMuted);
        // The carrier is always muted, so the mute key can only unmute it.
        return (heard, carrierMuted ? heardMuted : !heardMuted);
    }

    private void PassVolumeOn()
    {
        Interlocked.Exchange(ref _isVolumeWaiting, 0);
        if (_carrier is not { } carrier || _target is not { } target) return;
        try
        {
            var (heard, silent) = (target.AudioEndpointVolume, carrier.AudioEndpointVolume);
            if (!ShowsMuted)
            {
                if (Copy(silent, heard, onlyLevel: false)) Changed?.Invoke();
                return;
            }
            var before = (heard.MasterVolumeLevelScalar, heard.Mute);
            var (volume, muted) = AfterKey(before.MasterVolumeLevelScalar, before.Mute, silent.MasterVolumeLevelScalar, silent.Mute);
            if (!silent.Mute) silent.Mute = true;
            if ((volume, muted) == before) return;
            if (volume != before.MasterVolumeLevelScalar) heard.MasterVolumeLevelScalar = volume;
            if (muted != before.Mute) heard.Mute = muted;
            if (volume > CarrierTop) silent.MasterVolumeLevelScalar = CarrierTop;
            Changed?.Invoke();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
    }

    // ===== Devices come and go =====

    private void Recheck(int delay = 500)
    {
        if (!_disposed)
            try { _recheck.Change(delay, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    private Task RecheckAsync() => !_wanted ? Task.CompletedTask : Locked(async () =>
    {
        if (!_wanted) return;
        string? chosen = Interlocked.Exchange(ref _chosen, null);
        if (_route is not { } route)
        {
            await RouteAsync(DefaultOutput.Get(_devices, DataFlow.Render));
            return;
        }
        string? target = chosen != null && chosen != route.TargetId && AudioRoute.IsActive(_devices, chosen) ? chosen
            : AudioRoute.IsActive(_devices, route.TargetId) ? route.TargetId : NextTarget(route);
        bool intact = target == route.TargetId && _pump != null && AudioRoute.IsActive(_devices, route.CarrierId)
            && DefaultOutput.Get(_devices, DataFlow.Render) == route.CarrierId && _pump.IsAlive;
        if (!intact) await RouteAsync(target);
    });

    private string? NextTarget(AudioRoute gone)
    {
        string? best = null;
        int bestRank = int.MaxValue;
        foreach (var device in _devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            using (device)
            {
                if (device.ID == gone.TargetId) continue;
                int rank = AudioKind.FormFactor(device) is AudioKind.Display or AudioKind.Spdif or AudioKind.OtherDigital ? 1 : 0;
                if (rank < bestRank) (best, bestRank) = (device.ID, rank);
            }
        return best;
    }

    void IMMNotificationClient.OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        // Another output was picked in Windows while the equalizer works: follow it.
        if (!_wanted || flow != DataFlow.Render || role != Role.Multimedia || defaultDeviceId == CarrierId) return;
        _chosen = defaultDeviceId;
        Recheck();
    }
    void IMMNotificationClient.OnDeviceStateChanged(string deviceId, DeviceState newState) { if (_wanted) Recheck(); }
    void IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId) { }
    void IMMNotificationClient.OnDeviceRemoved(string deviceId) { if (_wanted) Recheck(); }
    void IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }

    public void Dispose()
    {
        if (_disposed) return;
        _wanted = false;
        bool hasGate = _gate.Wait(3000);
        _disposed = true;
        _recheck.Dispose();
        _volume.Dispose();
        // Called from the window thread, while the devices belong to background threads.
        Task.Run(() =>
        {
            Release(EqualizerState.Off);
            _devices.UnregisterEndpointNotificationCallback(this);
            _devices.Dispose();
        }).Wait(4000);
        _guard?.Dispose();
        _guard = null;
        if (hasGate) _gate.Dispose();
    }
}

/// <summary>What an audio device is, by its Windows properties.</summary>
public static class AudioKind
{
    public const uint Headphones = 3, Headset = 5, OtherDigital = 7, Spdif = 8, Display = 9;

    public static uint? FormFactor(MMDevice device) => EndpointFacts.FormFactor(device.ID);
    public static bool IsBluetooth(MMDevice device) => EndpointFacts.Bus(device.ID)?.StartsWith("BTH", StringComparison.OrdinalIgnoreCase) == true;
    /// <summary>The name of the device as Windows shows it, for example "Headphones (Arctis Nova 5X)".</summary>
    public static string NameOf(MMDevice device) => EndpointFacts.Name(device.ID) ?? "";
}
