using System.Collections.ObjectModel;
using System.Windows.Input;
using OmniControl.Core.Models;
using OmniControl.Plugins.Peripherals;
using OmniControl.Plugins.Peripherals.Audio;

namespace OmniControl.App.ViewModels;

// Mouse, keyboard, headphones and the equalizer.
public sealed partial class MainViewModel
{
    public MouseSettings Mouse { get; private set; } = null!;
    public KeyboardSettings Keyboard { get; private set; } = null!;
    public KeyMap KeyMap { get; private set; } = null!;
    public OmniReceiver Omni { get; } = new();
    public HeadsetReceiver Receiver { get; private set; } = null!;
    public WirelessHeadphones Wireless { get; private set; } = null!;

    public ICommand PickDevice { get; private set; } = null!;
    public ICommand CloseDiagnostics { get; private set; } = null!;

    /// <summary>"mouse", "keyboard", "headset" or "omni".</summary>
    private string _deviceView = "mouse";
    public string DeviceView { get => _deviceView; set { _deviceView = value; OnPropertyChanged(); OnPropertyChanged(nameof(DeviceBattery)); OnPropertyChanged(nameof(DevicePhoto)); OnPropertyChanged(nameof(AccessoryTitle)); } }

    /// <summary>A photo of the chosen device, or null for a model this program has none of.</summary>
    public string? DevicePhoto => DevicePhotos.For(DeviceView switch { "mouse" => Mouse.Name, "keyboard" => Keyboard.Name, "headset" => HeadphonesName, "omni" => Omni.LooksLike, _ => "" });

    /// <summary>The headphones that are playing now, or any connected ones.</summary>
    public AudioItem? Headphones => AudioItems.Where(a => a.IsHeadphones).OrderByDescending(a => a.IsDefault).FirstOrDefault();
    public AudioItem? Microphone => AudioItems.Where(a => a.IsCapture).OrderByDescending(a => a.IsDefault).FirstOrDefault();
    public string HeadphonesName => Headphones is { } item ? ShortName(item.Name) : Wireless.Name is { } away ? ShortName(away) : "Навушники";
    /// <summary>These headphones can do more, but only their USB receiver takes the commands.</summary>
    public bool NeedsReceiver => !Receiver.IsHere && HeadphonesName.Contains("Nova 5", StringComparison.OrdinalIgnoreCase);
    public bool CanChooseMicrophone => !Receiver.IsHere && Wireless.CanChooseMicrophone;

    public int? DeviceBattery => DeviceView switch
    {
        "mouse" => Mouse.Battery,
        "keyboard" => Keyboard.Battery,
        "headset" => Receiver.Battery ?? Devices.FirstOrDefault(d => d.IsHeadset && d.HasBattery)?.BatteryPercent,
        _ => null
    };

    /// <summary>Windows writes "Headphones (Arctis Nova 5X)"; the part in brackets is the device.</summary>
    public static string ShortName(string name)
    {
        int open = name.IndexOf('('), close = name.LastIndexOf(')');
        if (open > 0 && close > open + 1) name = name[(open + 1)..close];
        return name.StartsWith("SteelSeries ", StringComparison.OrdinalIgnoreCase) ? name[12..] : name;
    }

    private void BuildDevices()
    {
        BuildAccessories();
        Mouse = new MouseSettings(text => StatusToast = text);
        Keyboard = new KeyboardSettings(text => StatusToast = text);
        KeyMap = new KeyMap(Settings, _settingsService.Save, text => StatusToast = text);
        BuildProfiles();
        Receiver = new HeadsetReceiver(Settings, _settingsService.Save, text => StatusToast = text);
        Wireless = new WirelessHeadphones(text => StatusToast = text, async () => { await RefreshAudioAsync(); await RefreshDeviceSettingsAsync(); });
        PickDevice = new RelayCommand(p =>
        {
            DeviceView = p?.ToString() ?? "mouse";
            if (SceneId != "actions" || !_isReady) return;
            if (DeviceView == "headset") _ = CheckNovaAsync();
            if (DeviceView == "omni") _ = Omni.RefreshAsync(Mouse, Keyboard);
        });
        CloseDiagnostics = new RelayCommand(_ => DiagnosticsOutput = "");
        ShowGains(GainsOf(SelectedEqId));
        foreach (var band in EqBands) band.PropertyChanged += (_, _) => OnBandMoved();
    }

    private void BuildProfiles()
    {
        // The device shows the light of the chosen profile, and the light of this program comes back over it.
        async Task Changed()
        {
            await Task.WhenAll(Mouse.RefreshAsync(), Keyboard.RefreshAsync(), KeyMap.RefreshAsync());
            if (!_isDisposed) await RestoreLightsAsync();
        }
        void Say(string text) => StatusToast = text;

        IReadOnlyDictionary<int, MouseProfile>? mouse = null;
        Mouse.Profiles = new DeviceProfiles(Enumerable.Range(0, AsusMemory.MouseProfiles).Select(n => new ProfileChoice(n, $"{n + 1}", $"{n + 1} у миші")).ToArray(),
            "Миша не відповіла. Поворухніть її й спробуйте ще раз.",
            "Записати DPI, частоту, вирівнювання й сон цього профілю в решту чотири. Світло й кнопки не змінюються",
            AsusMouse.SetProfile,
            () => { var copy = AsusMouse.CopyToAll(); mouse = copy?.Before; return copy?.IsDone == true; },
            () => mouse != null && AsusMouse.Restore(mouse), Say, Changed);

        IReadOnlyDictionary<int, KeyboardProfile>? keyboard = null;
        IReadOnlyDictionary<int, int> Known(int number) => Settings.KeyActions.TryGetValue(number, out var keys) ? keys : new Dictionary<int, int>();
        // What this program knows about the keys follows what was written.
        void Remember(IEnumerable<(int Number, IReadOnlyDictionary<int, int> Keys)> written)
        {
            // The settings belong to the window, and the keyboard is written to in the background.
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                foreach (var (number, keys) in written) Settings.KeyActions[number] = new Dictionary<int, int>(keys);
                _settingsService.Save();
            });
        }
        Keyboard.Profiles = new DeviceProfiles(Enumerable.Range(1, AsusMemory.KeyboardProfiles).Select(n => n < AsusMemory.KeyboardProfiles
                ? new ProfileChoice(n, $"{n}", $"{n} у клавіатурі") : new ProfileChoice(n, "Тип.", "типовий у клавіатурі")).ToArray(),
            "Клавіатура не відповіла. Натисніть на ній клавішу й спробуйте ще раз.",
            "Записати сон і змінені клавіші цього профілю в решту. Світло не змінюється",
            AsusKeyboard.SetProfile,
            () =>
            {
                int? mine = AsusKeyboard.ActiveProfile();
                var copy = AsusKeyboard.CopyToAll(Known);
                keyboard = copy?.Before;
                if (copy?.IsDone != true || mine is not { } own) return false;
                Remember(copy.Before.Keys.Select(n => (n, Known(own))).ToArray());
                return true;
            },
            () =>
            {
                if (keyboard == null || !AsusKeyboard.Restore(Known, keyboard)) return false;
                Remember(keyboard.Select(k => (k.Key, k.Value.Keys)).ToArray());
                return true;
            }, Say, Changed);
    }

    public async Task RefreshDeviceSettingsAsync()
    {
        await Task.WhenAll(Mouse.RefreshAsync(), Keyboard.RefreshAsync(), Receiver.RefreshAsync(), Wireless.RefreshAsync());
        await Omni.RefreshAsync(Mouse, Keyboard);
        CheckFlash(Keyboard.Battery);
        if (DeviceView == "omni" && !Omni.IsHere && SceneId == "devices") DeviceView = "mouse";
        OnPropertyChanged(nameof(DeviceBattery));
        foreach (var name in new[] { nameof(DevicePhoto), nameof(HeadphonesName), nameof(NeedsReceiver), nameof(CanChooseMicrophone) }) OnPropertyChanged(name);
    }

    // ===== Equalizer =====

    public const string PlainSound = "flat", OwnSound = "own";

    public IReadOnlyList<EqBand> EqBands { get; } = EqFilter.BandsHz.Select(hz => new EqBand(hz)).ToArray();
    private bool _showingGains;
    private System.Windows.Threading.DispatcherTimer? _gainsSaver;

    private EqualizerState _eqState;
    /// <summary>Explains why the chosen sound is not heard. Empty when all is well.</summary>
    public string EqProblem => _eqState switch
    {
        EqualizerState.NeedsSecondOutput => "Потрібен ще один аудіовихід, наприклад монітор або динаміки: через нього Windows передає звук еквалайзеру.",
        EqualizerState.Failed => "Windows не віддала аудіопристрій. Закрийте програму, яка грає в монопольному режимі, і виберіть звук ще раз.",
        EqualizerState.On when _audioPlugin.Equalizer.ShowsMuted => "Windows показує перекреслений значок гучності, поки працює еквалайзер. Звук увімкнено, повзунок і клавіші діють.",
        _ => ""
    };
    public bool HasEqProblem => EqProblem.Length > 0;

    private double[] GainsOf(string id) => id == OwnSound ? Settings.CustomEqGains
        : _audioPlugin.GetEqPresets().FirstOrDefault(p => p.Id == id)?.BandGainsDb ?? new double[EqFilter.BandsHz.Length];

    private void ShowGains(IReadOnlyList<double> gains)
    {
        _showingGains = true;
        for (int i = 0; i < EqBands.Count; i++) EqBands[i].Gain = gains.ElementAtOrDefault(i);
        _showingGains = false;
    }

    /// <summary>The user's own curve stands among the ready ones, so there is a way back to it.</summary>
    private void ShowOwnSound()
    {
        var old = EqPresets.FirstOrDefault(p => p.Id == OwnSound);
        if (old != null) EqPresets.Remove(old);
        if (Settings.CustomEqGains.Any(g => g != 0))
            EqPresets.Add(new AudioEqPreset { Id = OwnSound, Name = "Своє", Description = "Ваше налаштування", BandGainsDb = Settings.CustomEqGains });
    }

    public async Task PickSoundAsync(string id)
    {
        RememberEq(id);
        _settingsService.Save();
        OnPropertyChanged(nameof(SelectedEqId));
        ShowGains(GainsOf(id));
        await ApplySoundAsync();
    }

    /// <summary>Plain sound needs no processing, so the equalizer steps aside completely.</summary>
    private async Task ApplySoundAsync()
    {
        if (!_audioPlugin.IsEnabled) return;
        var eq = _audioPlugin.Equalizer;
        eq.SetGains(GainsOf(SelectedEqId));
        await (SelectedEqId == PlainSound ? eq.TurnOffAsync() : eq.TurnOnAsync());
    }

    private void OnBandMoved()
    {
        if (_showingGains) return;
        Settings.CustomEqGains = EqBands.Select(b => b.Gain).ToArray();
        if (_audioPlugin.IsEnabled) _audioPlugin.Equalizer.SetGains(Settings.CustomEqGains);
        if (SelectedEqId != OwnSound)
        {
            RememberEq(OwnSound);
            OnPropertyChanged(nameof(SelectedEqId));
            _ = ApplySoundAsync();
        }
        if (_gainsSaver == null)
        {
            _gainsSaver = new() { Interval = TimeSpan.FromMilliseconds(600) };
            _gainsSaver.Tick += (_, _) => { _gainsSaver.Stop(); _settingsService.Save(); ShowOwnSound(); };
        }
        _gainsSaver.Stop();
        _gainsSaver.Start();
    }

    private void OnEqualizerChanged() => System.Windows.Application.Current?.Dispatcher.InvokeAsync(async () =>
    {
        if (_isDisposed) return;
        _eqState = _audioPlugin.Equalizer.State;
        OnPropertyChanged(nameof(EqProblem));
        OnPropertyChanged(nameof(HasEqProblem));
        // Another silent output was chosen, perhaps the one the cleaned voice needs.
        if (_soundWatch != null && (CleanVoice || CalmSound) && _eqCarrier != _audioPlugin.Equalizer.CarrierId)
        {
            _eqCarrier = _audioPlugin.Equalizer.CarrierId;
            await FollowSoundAsync();
        }
        else await RefreshAudioAsync();
    });
}

public sealed class EqBand(int hz) : Observable
{
    public int Hz { get; } = hz;
    public string Label => Hz >= 1000 ? $"{Hz / 1000}к" : $"{Hz}";
    private double _gain;
    public double Gain
    {
        get => _gain;
        set
        {
            double next = Math.Clamp(Math.Round(value * 2) / 2, -EqFilter.MaxGainDb, EqFilter.MaxGainDb);
            if (next == _gain) return;
            _gain = next;
            Changed();
        }
    }
}
