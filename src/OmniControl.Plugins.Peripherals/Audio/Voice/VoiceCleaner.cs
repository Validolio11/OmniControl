using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>Off; at work; the computer has no "Stereo Mix"; its output is in use, so the voice would mix with other sound; did not start.</summary>
public enum VoiceState { Off, On, NoMix, OutputInUse, Failed }

/// <summary>
/// Gives programs a microphone without noise, and needs no driver for it. The cleaned voice is played into the muted output of
/// the sound card, and "Stereo Mix" of the same card, which hears it all the same, becomes the main microphone.
/// </summary>
public sealed class VoiceCleaner : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private VoiceRoute? _route;
    private VoicePump? _pump;
    private Process? _guard;
    private bool _disposed;
    private (string? Microphone, string? Heard, string? Taken) _asked, _failed;

    public VoiceState State { get; private set; }
    /// <summary>The real microphone behind the clean one; null while nothing is cleaned.</summary>
    public string? MicrophoneId => _pump?.MicrophoneId;
    public string? CarrierId => _route?.CarrierId;
    public bool IsWorking => _pump?.IsWorking == true;
    public int Dropouts => _pump?.Dropouts ?? 0;
    /// <summary>It stopped by itself, for example because the microphone was unplugged.</summary>
    public event Action? Broken;

    private static readonly string[] MixNames = { "Stereo Mix", "Stereomix", "Стерео мікшер", "Стереомікшер", "Стерео микшер", "Стереомикшер", "Miks stereo", "Mixage stéréo", "Mezcla estéreo", "What U Hear" };
    public static bool IsMix(string name) => MixNames.Any(m => name.StartsWith(m, StringComparison.OrdinalIgnoreCase));
    /// <summary>"Realtek(R) Audio" of "Speakers (Realtek(R) Audio)".</summary>
    public static string CardOf(string name) => name.IndexOf(" (", StringComparison.Ordinal) is > 0 and var at ? name[(at + 2)..].TrimEnd(')') : name;

    /// <summary>Makes it so that the voice from this microphone is clean, or stops cleaning when there is none. Nothing happens when it is so already.</summary>
    /// <param name="heardId">The output the user listens to.</param>
    /// <param name="takenId">The silent output of the equalizer.</param>
    public async Task<VoiceState> FollowAsync(string? microphoneId, string? heardId = null, string? takenId = null)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { if (!_disposed) await Task.Run(() => FollowNowAsync(microphoneId, heardId, takenId)).ConfigureAwait(false); }
        finally { _gate.Release(); }
        return State;
    }

    /// <summary>Another microphone for the same way.</summary>
    public Task<VoiceState> ListenToAsync(string microphoneId) => FollowAsync(microphoneId, _asked.Heard, _asked.Taken);

    private async Task FollowNowAsync(string? microphoneId, string? heardId, string? takenId)
    {
        _asked = (microphoneId, heardId, takenId);
        if (microphoneId == null) { _failed = default; Release(VoiceState.Off); return; }
        // Every try switches a device on and off, Windows tells of that, and it would never end.
        if (_failed == _asked) return;
        _failed = default;
        using var devices = new MMDeviceEnumerator();
        if (FindMix(devices) is not var (mixId, mixIsOn, card)) { Release(VoiceState.NoMix); return; }
        // The clean microphone cannot be its own source.
        if (microphoneId == mixId) return;
        var outputs = OutputsOf(devices, card);
        if (outputs.Count == 0) { Release(VoiceState.NoMix); return; }
        if (outputs.Any(o => o == heardId || o == takenId)) { Release(VoiceState.OutputInUse); return; }

        bool isSameWay = _route is { } r && r.MixId == mixId && outputs.Contains(r.CarrierId);
        if (isSameWay && _pump is { IsAlive: true } pump && pump.MicrophoneId == microphoneId && DefaultOutput.Get(devices, DataFlow.Capture) == mixId) return;
        if (!isSameWay) Release(VoiceState.Off);
        else StopPump();
        try
        {
            // What another copy left behind is put back first, or its silent output would be remembered as the usual one.
            if (_route == null) VoiceRoute.RestoreIfLeft();
            if (_route == null) Take(devices, microphoneId, outputs[0], mixId, mixIsOn);
            else (_route = _route with { MicrophoneId = microphoneId }).Save();
            await StartAsync(microphoneId);
            // Last, so that no program ever gets a microphone in which nothing is heard.
            if (!DefaultOutput.Set(mixId)) throw new InvalidOperationException("Windows did not change the main microphone.");
            State = VoiceState.On;
        }
        catch (MixIsDeafException) { _failed = _asked; Release(VoiceState.NoMix); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or InvalidCastException or IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            _failed = _asked;
            Release(VoiceState.Failed);
        }
    }

    private void Take(MMDeviceEnumerator devices, string microphoneId, string carrierId, string mixId, bool mixIsOn)
    {
        using var carrier = devices.GetDevice(carrierId);
        var volume = carrier.AudioEndpointVolume;
        var before = (Level: volume.MasterVolumeLevelScalar, volume.Mute);
        // Its level can be read only while it is on. Nothing plays there yet.
        if (!mixIsOn && !DefaultOutput.SetVisible(mixId, true)) throw new InvalidOperationException("Windows did not switch Stereo Mix on.");
        for (int i = 0; i < 30 && !AudioRoute.IsActive(devices, mixId); i++) Thread.Sleep(100);
        using var mix = devices.GetDevice(mixId);
        var level = mix.AudioEndpointVolume;
        _route = new VoiceRoute(microphoneId, carrierId, before.Level, before.Mute, mixId, mixIsOn, level.MasterVolumeLevel, level.Mute);
        _route.Save();
        if (_guard is not { HasExited: false })
        {
            _guard?.Dispose();
            _guard = AudioRoute.StartGuard();
        }
        // Muted first, and only then loud.
        volume.Mute = true;
        volume.MasterVolumeLevelScalar = 1;
        level.Mute = false;
    }

    private async Task StartAsync(string microphoneId)
    {
        // Every start measures the way anew, and that begins with the level the mix had before.
        using (var devices = new MMDeviceEnumerator())
        using (var mix = devices.GetDevice(_route!.MixId)) mix.AudioEndpointVolume.MasterVolumeLevel = _route.MixLevelDb;
        var pump = new VoicePump(microphoneId, _route.CarrierId, _route.MixId);
        pump.Broken += () => Broken?.Invoke();
        _pump = pump;
        await pump.StartAsync();
    }

    private static (string Id, bool IsOn, string Card)? FindMix(MMDeviceEnumerator devices)
    {
        foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active | DeviceState.Disabled))
            using (device)
                if (AudioKind.NameOf(device) is var name && IsMix(name)) return (device.ID, device.State == DeviceState.Active, CardOf(name));
        return null;
    }

    private static List<string> OutputsOf(MMDeviceEnumerator devices, string card)
    {
        var found = new List<string>();
        foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            using (device)
                if (CardOf(AudioKind.NameOf(device)) == card && AudioKind.FormFactor(device) != AudioKind.Display) found.Add(device.ID);
        return found;
    }

    private void Release(VoiceState state)
    {
        StopPump();
        if (_route is { } route)
        {
            route.Restore();
            VoiceRoute.Forget();
        }
        _route = null;
        State = state;
    }

    private void StopPump()
    {
        _pump?.Dispose();
        _pump = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        bool hasGate = _gate.Wait(5000);
        _disposed = true;
        // Called from the window thread, while the devices belong to background threads.
        Task.Run(() => Release(VoiceState.Off)).Wait(6000);
        _guard?.Dispose();
        if (hasGate) _gate.Dispose();
    }
}
