using NAudio.CoreAudioApi;
using OmniControl.Core.Models;
using OmniControl.Core.Plugins;
using OmniControl.Plugins.Peripherals.Audio;

namespace OmniControl.Plugins.Peripherals;

/// <summary>Volume, mute, balance and the default device of every audio endpoint, and the built-in equalizer.</summary>
public sealed class AudioAndEqPlugin : IAudioPlugin
{
    private static readonly List<AudioEqPreset> Presets = new()
    {
        new AudioEqPreset
        {
            Id = "flat",
            Name = "Чистий звук",
            Description = "Без змін",
            BandGainsDb = new double[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }
        },
        new AudioEqPreset
        {
            Id = "fps",
            Name = "Кроки у грі",
            Description = "Менше гулу, чіткіші кроки",
            BandGainsDb = new double[] { -4.0, -3.0, -1.5, 0.0, 1.0, 2.0, 4.5, 5.5, 4.0, 1.5 }
        },
        new AudioEqPreset
        {
            Id = "gaming",
            Name = "Об’ємний звук",
            Description = "Глибокі вибухи й чіткі деталі",
            BandGainsDb = new double[] { 3.5, 3.0, 1.5, 0.0, -0.5, 0.5, 2.0, 3.0, 2.5, 1.5 }
        },
        new AudioEqPreset
        {
            Id = "music",
            Name = "Музика",
            Description = "Більше басу й високих частот",
            BandGainsDb = new double[] { 4.0, 3.5, 1.5, 0.0, -1.0, 0.0, 1.5, 2.5, 3.5, 3.0 }
        },
        new AudioEqPreset
        {
            Id = "voice",
            Name = "Голос",
            Description = "Чіткіша мова у дзвінках і відео",
            BandGainsDb = new double[] { -3.0, -2.0, 0.0, 2.0, 3.5, 4.0, 3.0, 1.0, -1.0, -2.0 }
        },
        new AudioEqPreset
        {
            Id = "bass",
            Name = "Глибокий бас",
            Description = "Більше басу й ударних",
            BandGainsDb = new double[] { 6.0, 5.5, 3.5, 1.5, 0.0, 0.0, 0.5, 1.0, 1.0, 0.5 }
        }
    };

    public string Id => "audio.wasapi";
    public string Name => "Звук і еквалайзер";
    public string Description => "Гучність, основний пристрій, мікрофон і вбудований еквалайзер для всього звуку Windows.";
    public string Version => "1.0.0";
    public bool RequiresElevation => false;
    public bool IsSupported => true;
    public bool IsEnabled { get; set; } = true;
    public string StatusMessage { get; private set; } = "Очікування ініціалізації";

    /// <summary>Works on the whole sound of Windows. Nothing has to be installed for it.</summary>
    public Equalizer Equalizer => _equalizer.Value;
    private readonly Lazy<Equalizer> _equalizer;

    /// <summary>Takes the noise out of the microphone for all programs.</summary>
    public VoiceCleaner Voice { get; } = new();
    /// <summary>Covers the noise around the user.</summary>
    public CalmSound Calm { get; } = new();

    public AudioAndEqPlugin() => _equalizer = new(() => Task.Run(() => new Equalizer { Reserved = () => Voice.CarrierId }).Result);

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        // A record is left only when the program was closed by force: the sound is still on the silent output.
        await Task.Run(() => { VoiceRoute.RestoreIfLeft(); AudioRoute.RestoreIfLeft(); }, cancellationToken);
        StatusMessage = "Працює";
    }

    public Task<IReadOnlyList<AudioEndpointInfo>> GetAudioEndpointsAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<AudioEndpointInfo>>(() =>
        {
            var list = new List<AudioEndpointInfo>();
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                // While the equalizer works, Windows plays into the carrier but the user hears the target.
                var eq = _equalizer.IsValueCreated ? Equalizer : null;
                string? defaultRenderId = eq?.TargetId ?? DefaultOutput.Get(enumerator, DataFlow.Render);
                string? defaultCaptureId = Voice.MicrophoneId ?? DefaultOutput.Get(enumerator, DataFlow.Capture);

                foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    using (dev)
                    {
                        var output = BuildEndpoint(dev, false, dev.ID == defaultRenderId, dev.ID == eq?.CarrierId);
                        output.IsVoiceCarrier = dev.ID == Voice.CarrierId;
                        list.Add(output);
                    }
                }

                foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                {
                    // Not a microphone: it hears what the computer plays.
                    using (dev) if (!VoiceCleaner.IsMix(AudioKind.NameOf(dev))) list.Add(BuildEndpoint(dev, true, dev.ID == defaultCaptureId, false));
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"WASAPI помилка: {ex.Message}";
            }

            return list;
        }, cancellationToken);
    }

    private static AudioEndpointInfo BuildEndpoint(MMDevice dev, bool isCapture, bool isDefault, bool isCarrier)
    {
        var info = new AudioEndpointInfo
        {
            Id = dev.ID,
            Name = AudioKind.NameOf(dev),
            IsCapture = isCapture,
            IsDefault = isDefault,
            IsCarrier = isCarrier,
            IsHeadphones = !isCapture && (AudioKind.FormFactor(dev) is AudioKind.Headphones or AudioKind.Headset || AudioKind.IsBluetooth(dev)),
            IsDisplay = AudioKind.FormFactor(dev) == AudioKind.Display,
            IsReceiver = NovaAudio.Identify(EndpointFacts.Name(dev.ID), EndpointFacts.Bus(dev.ID)) == NovaLink.Usb
        };
        try
        {
            var volume = dev.AudioEndpointVolume;
            info.VolumePercent = Math.Clamp((int)Math.Round(volume.MasterVolumeLevelScalar * 100f), 0, 100);
            info.IsMuted = volume.Mute;
            if (!isCapture && volume.Channels.Count == 2)
                info.Balance = BalanceOf(volume.Channels[0].VolumeLevelScalar, volume.Channels[1].VolumeLevelScalar);
        }
        catch (System.Runtime.InteropServices.COMException) { }
        return info;
    }

    /// <summary>From -100, only the left side, to 100, only the right one.</summary>
    public static int BalanceOf(float left, float right)
        => Math.Max(left, right) is > 0 and var loud ? (int)Math.Round((right - left) / loud * 100) : 0;

    public static (float Left, float Right) SidesOf(float volume, int balance)
        => (volume * Math.Min(1, 1 - balance / 100f), volume * Math.Min(1, 1 + balance / 100f));

    private static Task<bool> Change(string endpointId, Func<AudioEndpointVolume, bool> action, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var dev = enumerator.GetDevice(endpointId);
            return action(dev.AudioEndpointVolume);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException)
        {
            return false;
        }
    }, cancellationToken);

    public Task<bool> SetVolumeAsync(string endpointId, int volumePercent, CancellationToken cancellationToken = default)
        => Change(endpointId, volume => { volume.MasterVolumeLevelScalar = Math.Clamp(volumePercent, 0, 100) / 100f; return true; }, cancellationToken);

    public Task<bool> SetMuteAsync(string endpointId, bool muted, CancellationToken cancellationToken = default)
        => Change(endpointId, volume => { volume.Mute = muted; return true; }, cancellationToken);

    public Task<bool> SetBalanceAsync(string endpointId, int balance) => Change(endpointId, volume =>
    {
        if (volume.Channels.Count != 2) return false;
        (volume.Channels[0].VolumeLevelScalar, volume.Channels[1].VolumeLevelScalar) = SidesOf(volume.MasterVolumeLevelScalar, Math.Clamp(balance, -100, 100));
        return true;
    });

    public async Task<bool> SetDefaultEndpointAsync(string endpointId, CancellationToken cancellationToken = default)
    {
        bool isOutput = !endpointId.StartsWith("{0.0.1.", StringComparison.Ordinal);
        if (isOutput && _equalizer.IsValueCreated && Equalizer.State == EqualizerState.On)
            return await Equalizer.ListenOnAsync(endpointId) != EqualizerState.Failed;
        if (!isOutput && Voice.State == VoiceState.On) return await Voice.ListenToAsync(endpointId) == VoiceState.On;
        return await Task.Run(() => DefaultOutput.Set(endpointId), cancellationToken);
    }

    public IReadOnlyList<AudioEqPreset> GetEqPresets() => Presets;

    public void Dispose()
    {
        Calm.Dispose();
        Voice.Dispose();
        if (_equalizer.IsValueCreated) Equalizer.Dispose();
    }
}
