using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.CoreAudioApi;

namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>
/// What has to be put back when the voice is not cleaned any more. The output stands muted at full level meanwhile, so this is
/// written to disk before anything is changed, and the small guard process reads it when the program was closed by force.
/// </summary>
public sealed record VoiceRoute(string MicrophoneId, string CarrierId, float CarrierVolume, bool CarrierMuted, string MixId, bool MixWasOn, float MixLevelDb, bool MixMuted)
{
    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OmniControl", "voice-route.json");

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

    public static void RestoreIfLeft()
    {
        VoiceRoute? left = null;
        try { if (File.Exists(FilePath)) left = JsonSerializer.Deserialize<VoiceRoute>(File.ReadAllText(FilePath)); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        if (left == null) return;
        left.Restore();
        Forget();
    }

    public void Restore()
    {
        using var devices = new MMDeviceEnumerator();
        // Only our own choice is undone: the user may have picked another microphone meanwhile.
        if (DefaultOutput.Get(devices, DataFlow.Capture) == MixId && AudioRoute.IsActive(devices, MicrophoneId)) DefaultOutput.Set(MicrophoneId);
        Quietly(() =>
        {
            using var mix = devices.GetDevice(MixId);
            (mix.AudioEndpointVolume.MasterVolumeLevel, mix.AudioEndpointVolume.Mute) = (MixLevelDb, MixMuted);
        });
        if (!MixWasOn) DefaultOutput.SetVisible(MixId, false);
        Quietly(() =>
        {
            using var carrier = devices.GetDevice(CarrierId);
            // The level first: at full level it must never be heard.
            carrier.AudioEndpointVolume.MasterVolumeLevelScalar = CarrierVolume;
            carrier.AudioEndpointVolume.Mute = CarrierMuted;
        });
    }

    /// <summary>A device that is gone keeps its settings in Windows and is not in use.</summary>
    private static void Quietly(Action action)
    {
        try { action(); } catch (Exception ex) when (ex is COMException or InvalidCastException) { }
    }
}
