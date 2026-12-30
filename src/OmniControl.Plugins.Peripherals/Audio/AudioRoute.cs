using System.Diagnostics;
using System.Text.Json;
using NAudio.CoreAudioApi;

namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>
/// What has to be put back when the equalizer stops. Written to disk before anything is changed, so the
/// sound can be restored even after the program was closed by force.
/// </summary>
public sealed record AudioRoute(string TargetId, string CarrierId, float CarrierVolume, bool CarrierMuted, string? Monitor = null, int? MonitorVolume = null)
{
    public const string GuardArgument = "--audio-guard";

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OmniControl", "audio-route.json");

    public static AudioRoute? Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<AudioRoute>(File.ReadAllText(FilePath)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string draft = FilePath + ".new";
        File.WriteAllText(draft, JsonSerializer.Serialize(this));
        File.Move(draft, FilePath, overwrite: true);
    }

    public static void Forget()
    {
        try { File.Delete(FilePath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Gives the sound back to the real output and the silent one its own volume. False when monitor speakers could not yet be restored.</summary>
    public bool Restore()
    {
        using var devices = new MMDeviceEnumerator();
        bool targetIsHere = IsActive(devices, TargetId);
        // Only undo our own change: the user may have chosen another output meanwhile.
        if (targetIsHere && DefaultOutput.Get(devices, DataFlow.Render) == CarrierId)
        {
            DefaultOutput.Set(TargetId);
            Thread.Sleep(300); // programs need a moment to move, or they would be heard from the wrong output
        }
        return RestoreCarrier(devices);
    }

    public bool RestoreCarrier(MMDeviceEnumerator devices)
    {
        try
        {
            using var carrier = devices.GetDevice(CarrierId);
            carrier.AudioEndpointVolume.MasterVolumeLevelScalar = CarrierVolume;
            carrier.AudioEndpointVolume.Mute = CarrierMuted;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidCastException)
        {
            // The device is unplugged. Windows keeps its volume, and it is not in use.
        }
        // Last, when nothing plays there any more.
        return Monitor == null || MonitorVolume is not int volume || MonitorSpeakers.Set(Monitor, volume);
    }

    public static bool IsActive(MMDeviceEnumerator devices, string id)
    {
        try { using var device = devices.GetDevice(id); return device.State == DeviceState.Active; }
        catch (System.Runtime.InteropServices.COMException) { return false; }
    }

    public static void RestoreIfLeft()
    {
        if (Load() is not { } route) return;
        if (route.Restore()) Forget();
    }

    /// <summary>A small second process that waits for this one to end and then checks the sound.</summary>
    public static Process? StartGuard()
    {
        if (Environment.ProcessPath is not { } exe || !Path.GetFileName(exe).Equals("OmniControl.exe", StringComparison.OrdinalIgnoreCase)) return null;
        return Process.Start(new ProcessStartInfo(exe, $"{GuardArgument} {Environment.ProcessId}") { UseShellExecute = false, CreateNoWindow = true });
    }

    public static void RunGuard(int processId)
    {
        try { using var app = Process.GetProcessById(processId); app.WaitForExit(); }
        catch (ArgumentException) { }
        VoiceRoute.RestoreIfLeft();
        RestoreIfLeft();
    }
}
