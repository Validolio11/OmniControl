using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using OmniControl.Core.Models;
using OmniControl.Core.Services;
using OmniControl.Plugins.Peripherals;
using OmniControl.Plugins.Peripherals.Audio;

namespace OmniControl.App.ViewModels;

// The queues of outputs and microphones.
public sealed partial class MainViewModel
{
    /// <summary>Everything in the queue, also what is not connected now.</summary>
    public ObservableCollection<AudioItem> Outputs { get; } = new();
    public ObservableCollection<AudioItem> Microphones { get; } = new();
    public bool HasOutputs => Outputs.Count > 0;
    public bool HasMicrophones => Microphones.Count > 0;
    public bool HasSound => HasOutputs || HasMicrophones;

    public ICommand RaiseSound { get; private set; } = null!;
    public ICommand LowerSound { get; private set; } = null!;
    public ICommand ForgetSound { get; private set; } = null!;

    private readonly SemaphoreSlim _soundGate = new(1, 1);
    private SoundWatch? _soundWatch;
    private DispatcherTimer? _soundDelay, _receiverTimer;
    private bool _isHeadsetOff, _isAskingReceiver;
    private long _movedAt;

    /// <summary>After a device came Windows chooses one itself, a little later. Until then its choice is not the one of the user.</summary>
    private const int WindowsDecides = 4000;

    private List<QueuedSound> QueueOf(bool isCapture) => isCapture ? Settings.SoundMicrophones : Settings.SoundOutputs;
    private bool IsUsable(AudioEndpointInfo device) => !(device.IsReceiver && _isHeadsetOff);

    private VoiceState _voiceState;
    private string? _eqCarrier;

    public bool CleanVoice
    {
        get => Settings.CleanVoice;
        set
        {
            if (value == Settings.CleanVoice) return;
            Settings.CleanVoice = value;
            _settingsService.Save();
            OnPropertyChanged();
            StatusToast = value ? "Вмикаю очищення голосу…" : "Очищення голосу вимкнено";
            _ = FollowSoundAsync();
        }
    }

    /// <summary>Why the voice is not cleaned although it should be.</summary>
    public string VoiceProblem => !CleanVoice ? "" : _voiceState switch
    {
        VoiceState.NoMix => "Звукова карта не має робочого «Stereo Mix», а без нього очищений голос не передати програмам.",
        VoiceState.OutputInUse => "Чекає на навушники: динаміки ноутбука зараз зайняті.",
        VoiceState.Failed => "Не вдалося ввімкнути очищення. Вимкніть його й увімкніть ще раз.",
        _ => ""
    };
    public bool HasVoiceProblem => VoiceProblem.Length > 0;

    public bool CalmSound
    {
        get => Settings.CalmSound;
        set
        {
            if (value == Settings.CalmSound) return;
            Settings.CalmSound = value;
            _settingsService.Save();
            OnPropertyChanged();
            _ = FollowSoundAsync();
        }
    }

    public int CalmLevel
    {
        get => Settings.CalmLevel;
        set
        {
            Settings.CalmLevel = _audioPlugin.Calm.Level = Math.Clamp(value, 0, 100);
            OnPropertyChanged();
            SavePreferences();
        }
    }

    public CalmKind CalmKind
    {
        get => Settings.CalmKind;
        set
        {
            if (value == Settings.CalmKind) return;
            Settings.CalmKind = _audioPlugin.Calm.Kind = value;
            _settingsService.Save();
            OnPropertyChanged();
        }
    }

    public bool CalmDuckWithMedia
    {
        get => Settings.CalmDuckWithMedia;
        set
        {
            if (value == Settings.CalmDuckWithMedia) return;
            Settings.CalmDuckWithMedia = _audioPlugin.Calm.DuckWithMedia = value;
            _settingsService.Save();
            OnPropertyChanged();
        }
    }

    public ICommand PickCalm { get; private set; } = null!;

    public IReadOnlyList<CalmChoice> CalmOptions { get; } =
    [
        new(CalmKind.Balanced, "Баланс", "Рівний м’який шум без різких високих — універсальне маскування"),
        new(CalmKind.Dark, "Темний", "Глибокий теплий шум — найкраще перекриває гул вентиляторів"),
        new(CalmKind.Bright, "Яскравий", "Світлий шум — прикриває кліки клавіатури, миші й розмови"),
        new(CalmKind.Rain, "Дощ", "Рівний дощ із м’якими краплями й живим стерео"),
        new(CalmKind.Ocean, "Океан", "Повільні хвилі й теплий прибій без різких пауз"),
        new(CalmKind.Stream, "Струмок", "Течія води — природно маскує голоси й середній шум")
    ];

    /// <summary>It never plays out loud, only into headphones.</summary>
    public bool IsCalmWaiting => CalmSound && _audioPlugin.Calm.OutputId == null;

    /// <summary>Through the main output of Windows, so the equalizer passes it on as any other sound.</summary>
    private async Task FollowCalmAsync()
    {
        _audioPlugin.Calm.Level = CalmLevel;
        _audioPlugin.Calm.Kind = CalmKind;
        _audioPlugin.Calm.DuckWithMedia = CalmDuckWithMedia;
        string? output = null;
        if (CalmSound)
        {
            var now = await _audioPlugin.GetAudioEndpointsAsync();
            if (now.FirstOrDefault(s => s is { IsCapture: false, IsDefault: true }) is { IsHeadphones: true } heard && IsUsable(heard))
                output = _audioPlugin.Equalizer.CarrierId ?? heard.Id;
        }
        await _audioPlugin.Calm.FollowAsync(output);
        OnPropertyChanged(nameof(IsCalmWaiting));
    }

    private void BuildSound()
    {
        PickCalm = new RelayCommand(p => { if (p is CalmKind kind) CalmKind = kind; });
        RaiseSound = new RelayCommand(async p => await MoveSoundAsync(p as string, -1));
        LowerSound = new RelayCommand(async p => await MoveSoundAsync(p as string, +1));
        ForgetSound = new RelayCommand(p =>
        {
            foreach (var queue in new[] { Settings.SoundOutputs, Settings.SoundMicrophones }) queue.RemoveAll(q => q.Id == p as string);
            _settingsService.Save();
            ShowSound();
        });
    }

    private void StartSound()
    {
        if (_isDisposed || _soundWatch != null) return;
        _soundDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _soundDelay.Tick += (_, _) => { _soundDelay.Stop(); _ = FollowSoundAsync(); };
        _soundWatch = new SoundWatch(isDevice => System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => OnSoundChanged(isDevice)));
        // The receiver of the Nova stays in Windows when the headset is switched off, so the receiver itself is asked.
        _receiverTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _receiverTimer.Tick += (_, _) => _ = LookAtReceiverAsync();
        _receiverTimer.Start();
        _audioPlugin.Voice.Broken += () => System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => OnSoundChanged(true));
        _ = FollowSoundAsync();
    }

    private void StopSound()
    {
        _soundDelay?.Stop();
        _receiverTimer?.Stop();
        _soundWatch?.Dispose();
    }

    /// <summary>Another device chosen in Windows stays until something is connected or disconnected.</summary>
    private void OnSoundChanged(bool isDevice)
    {
        if (_isDisposed || _soundDelay == null) return;
        long now = Environment.TickCount64;
        if (isDevice) _movedAt = now;
        else if (now - _movedAt > WindowsDecides)
        {
            if (_isWatched) _ = RefreshAudioAsync();
            return;
        }
        _soundDelay.Stop();
        _soundDelay.Start();
    }

    private async Task LookAtReceiverAsync()
    {
        if (_isAskingReceiver || _isDisposed || !_audioPlugin.IsEnabled || !_sounds.Any(s => s.IsReceiver)) return;
        _isAskingReceiver = true;
        try { if (await AskReceiverAsync()) await FollowSoundAsync(); }
        finally { _isAskingReceiver = false; }
    }

    /// <summary>True when the headset was switched on or off since the last question. No answer is no news.</summary>
    private async Task<bool> AskReceiverAsync()
    {
        if (await Task.Run(NovaHeadset.Read) is not { } headset || headset.IsOn == !_isHeadsetOff) return false;
        _isHeadsetOff = !headset.IsOn;
        return true;
    }

    /// <summary>What Windows had at the last look.</summary>
    private IReadOnlyList<AudioEndpointInfo> _sounds = [];

    /// <summary>Gives the sound and the microphone to the first of each queue that can be used now.</summary>
    private async Task FollowSoundAsync()
    {
        await _soundGate.WaitAsync();
        try
        {
            if (_isDisposed || !_audioPlugin.IsEnabled) return;
            _sounds = await _audioPlugin.GetAudioEndpointsAsync();
            LearnSound();
            if (_sounds.Any(s => s.IsReceiver)) await AskReceiverAsync();
            foreach (bool isCapture in new[] { false, true })
            {
                var usable = _sounds.Where(s => s.IsCapture == isCapture && IsUsable(s)).ToList();
                if (SoundQueue.Choose(QueueOf(isCapture), usable) is not { } id || usable.First(s => s.Id == id) is not { IsDefault: false } device) continue;
                // That output stands muted at full level while it carries the voice. It is given back before anybody listens to it.
                if (id == _audioPlugin.Voice.CarrierId) await _audioPlugin.Voice.FollowAsync(null);
                bool ok = await _audioPlugin.SetDefaultEndpointAsync(id);
                StatusToast = ok ? $"{(isCapture ? "Мікрофон" : "Звук")}: {device.Name}" : $"Не вдалося перемкнути на «{device.Name}»";
            }
            await FollowVoiceAsync();
            await FollowCalmAsync();
        }
        finally { _soundGate.Release(); }
        await RefreshAudioAsync();
    }

    /// <summary>The first microphone of the queue goes through the network, as long as its way to the programs is free.</summary>
    private async Task FollowVoiceAsync()
    {
        var before = _voiceState;
        if (!CleanVoice) _voiceState = await _audioPlugin.Voice.FollowAsync(null);
        else
        {
            var now = await _audioPlugin.GetAudioEndpointsAsync();
            string? microphone = SoundQueue.Choose(Settings.SoundMicrophones, now.Where(s => s.IsCapture && IsUsable(s)));
            _voiceState = await _audioPlugin.Voice.FollowAsync(microphone, now.FirstOrDefault(s => s is { IsCapture: false, IsDefault: true })?.Id, now.FirstOrDefault(s => s.IsCarrier)?.Id);
        }
        if (_voiceState != before && _voiceState == VoiceState.On) StatusToast = "Голос очищується, щойно програма слухає мікрофон";
        OnPropertyChanged(nameof(VoiceProblem));
        OnPropertyChanged(nameof(HasVoiceProblem));
    }

    private void LearnSound()
    {
        // Until 1.38.0 it stood among the microphones when it was switched on.
        bool hadMix = Settings.SoundMicrophones.RemoveAll(q => VoiceCleaner.IsMix(q.Name)) > 0;
        // Both queues, so no short circuit here.
        bool isChanged = SoundQueue.Learn(Settings.SoundOutputs, _sounds.Where(s => !s.IsCapture).ToList());
        isChanged |= SoundQueue.Learn(Settings.SoundMicrophones, _sounds.Where(s => s.IsCapture).ToList());
        if (isChanged || hadMix) _settingsService.Save();
    }

    private Task MoveSoundAsync(string? id, int by)
    {
        bool isCapture = Settings.SoundMicrophones.Any(q => q.Id == id);
        return PlaceSoundAsync(id, isCapture, QueueOf(isCapture).FindIndex(q => q.Id == id) + by);
    }

    private async Task PlaceSoundAsync(string? id, bool isCapture, int to)
    {
        if (id == null) return;
        if (SoundQueue.Move(QueueOf(isCapture), id, to))
        {
            _settingsService.Save();
            ShowSound();
        }
        await FollowSoundAsync();
    }

    private void ShowSound()
    {
        Show(Outputs, false);
        Show(Microphones, true);
        foreach (var name in new[] { nameof(HasOutputs), nameof(HasMicrophones), nameof(HasSound) }) OnPropertyChanged(name);

        void Show(ObservableCollection<AudioItem> list, bool isCapture)
        {
            list.Clear();
            if (!_audioPlugin.IsEnabled) return;
            var queue = QueueOf(isCapture);
            for (int i = 0; i < queue.Count; i++)
            {
                var (id, name) = queue[i];
                var item = AudioItems.FirstOrDefault(a => a.Id == id) ?? new AudioItem(new AudioEndpointInfo { Id = id, Name = name, IsCapture = isCapture }, this) { IsHere = false };
                (item.Place, item.IsLast, item.IsHeadsetOff) = (i + 1, i == queue.Count - 1, item.IsReceiver && _isHeadsetOff);
                list.Add(item);
            }
        }
    }
}

public sealed record CalmChoice(CalmKind Kind, string Name, string Hint);
