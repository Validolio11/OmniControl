using System.Windows.Input;
using OmniControl.Plugins.Peripherals;

namespace OmniControl.App.ViewModels;

/// <summary>One of the four DPI levels stored in the mouse.</summary>
public sealed class DpiLevel(int index, int dpi) : Observable
{
    public int Index { get; } = index;
    private int _dpi = dpi;
    public int Dpi { get => _dpi; set { _dpi = value; Changed(); } }
}

public sealed class MouseSettings : Observable
{
    private readonly Action<string> _tell;
    private int _picked, _rate, _speed, _lines, _doubleClick;
    private bool _snapping, _acceleration, _swap;

    public MouseSettings(Action<string> tell)
    {
        _tell = tell;
        PickLevel = new RelayCommand(p => { _picked = Convert.ToInt32(p); Changed(nameof(Picked)); Changed(nameof(Dpi)); });
        PickRate = new RelayCommand(p => Rate = Convert.ToInt32(p));
        PickSleep = new RelayCommand(p => SleepMinutes = Convert.ToInt32(p));
    }

    public ICommand PickLevel { get; }
    public ICommand PickRate { get; }
    public ICommand PickSleep { get; }

    /// <summary>Set once by the owner of the page.</summary>
    public DeviceProfiles? Profiles { get; internal set; }

    private int _sleep;
    /// <summary>The mouse has told when it falls asleep.</summary>
    public bool HasSleep { get; private set; }
    /// <summary>0 means never.</summary>
    public int SleepMinutes
    {
        get => _sleep;
        set => Set(ref _sleep, value, () => AsusMouse.SetSleep(value), ok => Tell(ok, value == 0 ? "Миша не засинатиме в цьому профілі" : $"Миша засинатиме через {value} хв"));
    }

    // ===== Kept in the mouse =====

    public IReadOnlyList<DpiLevel> Levels { get; private set; } = Array.Empty<DpiLevel>();
    /// <summary>The mouse has answered, so its own memory can be changed.</summary>
    public bool HasMemory => Levels.Count > 0;
    public int? Battery { get; private set; }
    private string? _model;
    public string Name => _model ?? (HasMemory ? "Миша ROG" : "Миша");

    public int Picked => _picked;
    public int Dpi
    {
        get => HasMemory ? Levels[_picked].Dpi : 800;
        set
        {
            if (!HasMemory) return;
            int dpi = Math.Clamp((int)Math.Round(value / 50.0) * 50, 100, 36000), level = _picked;
            if (dpi == Levels[level].Dpi) return;
            Levels[level].Dpi = dpi;
            int shown = 0;
            Set(ref shown, dpi, () => AsusMouse.SetDpi(level, dpi), ok => Tell(ok, $"DPI {dpi} збережено в миші"), slot: $"{nameof(Dpi)} {level}");
        }
    }

    /// <summary>Enough for a hand; higher only when the mouse already uses more.</summary>
    public int DpiLimit => Math.Max(6400, Levels.Select(l => l.Dpi).DefaultIfEmpty().Max());

    /// <summary>The ROG Polling Rate Booster is there, so the mouse may report more than 1000 times a second.</summary>
    public bool HasBooster { get; private set; }
    public int Rate { get => _rate; set => Set(ref _rate, value, () => AsusMouse.SetRate(value), ok => Tell(ok, $"Частота опитування {value} Гц")); }
    public bool Snapping { get => _snapping; set => Set(ref _snapping, value, () => AsusMouse.SetAngleSnapping(value), ok => Tell(ok, null)); }

    // ===== Kept in Windows, for any mouse =====

    public int Speed { get => _speed; set => Set(ref _speed, value, () => { WindowsInput.PointerSpeed = value; return true; }); }
    public int Lines { get => _lines; set => Set(ref _lines, value, () => { WindowsInput.ScrollLines = value; return true; }); }
    public int DoubleClick { get => _doubleClick; set => Set(ref _doubleClick, value, () => { WindowsInput.DoubleClickMs = value; return true; }); }
    public bool Acceleration { get => _acceleration; set => Set(ref _acceleration, value, () => { WindowsInput.Acceleration = value; return true; }); }
    public bool Swap { get => _swap; set => Set(ref _swap, value, () => { WindowsInput.SwapButtons = value; return true; }); }

    private void Tell(bool ok, string? success)
    {
        if (!ok) { _tell("Миша не відповіла. Поворухніть її й спробуйте ще раз."); _ = RefreshAsync(); }
        else if (success != null) _tell(success);
    }

    public async Task RefreshAsync()
    {
        var state = await Task.Run(AsusMouse.Read);
        _model = await Task.Run(() => AsusPaired.Names().Mouse);
        bool same = state != null && Levels.Select(l => l.Dpi).SequenceEqual(state.Dpi);
        if (!same) Levels = state?.Dpi.Select((dpi, i) => new DpiLevel(i, dpi)).ToArray() ?? Array.Empty<DpiLevel>();
        if (!same || _picked >= Levels.Count) _picked = state?.ActiveStage ?? 0;
        (Battery, _rate, _snapping) = (state?.Battery, state?.PollingHz ?? 0, state?.AngleSnapping ?? false);
        HasBooster = state?.HasBooster ?? false;
        (HasSleep, _sleep) = (state?.SleepMinutes != null, state?.SleepMinutes ?? 0);
        if (Profiles != null) Profiles.Active = state?.Profile;
        _speed = WindowsInput.PointerSpeed;
        _lines = Math.Clamp(WindowsInput.ScrollLines, 1, 20);
        _doubleClick = Math.Clamp(WindowsInput.DoubleClickMs, 200, 900);
        _acceleration = WindowsInput.Acceleration;
        _swap = WindowsInput.SwapButtons;
        Changed(string.Empty);
    }
}

public sealed class KeyboardSettings : Observable
{
    private int _speed, _delay;
    private bool _calmShift;

    public int Speed { get => _speed; set => Set(ref _speed, value, () => { WindowsInput.RepeatSpeed = value; return true; }); }
    public string SpeedText => $"{2 + Math.Round(_speed / 31.0 * 28):0}/с";
    public int Delay { get => _delay; set => Set(ref _delay, value, () => { WindowsInput.RepeatDelay = value; return true; }); }
    public string DelayText => $"{(_delay + 1) * 0.25:0.##} с";
    /// <summary>Five presses of Shift do nothing.</summary>
    public bool CalmShift { get => _calmShift; set => Set(ref _calmShift, value, () => { WindowsInput.StickyKeysShortcut = !value; return true; }); }

    private readonly Action<string> _tell;

    public KeyboardSettings(Action<string> tell)
    {
        _tell = tell;
        PickSleep = new RelayCommand(p => SleepMinutes = Convert.ToInt32(p));
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Speed)) Changed(nameof(SpeedText));
            if (e.PropertyName == nameof(Delay)) Changed(nameof(DelayText));
        };
    }

    // ===== Kept in a ROG keyboard =====

    /// <summary>Set once by the owner of the page.</summary>
    public DeviceProfiles? Profiles { get; internal set; }

    private string? _model;
    private int _sleep;

    public string Name => _model ?? "Клавіатура";
    /// <summary>The keyboard has answered, so its own memory can be changed.</summary>
    public bool HasMemory { get; private set; }
    /// <summary>The receiver knows the keyboard, but it does not answer.</summary>
    public bool IsAsleep => _model != null && !HasMemory;
    public int? Battery { get; private set; }

    public ICommand PickSleep { get; }
    /// <summary>0 means never.</summary>
    public int SleepMinutes
    {
        get => _sleep;
        set => Set(ref _sleep, value, () => AsusKeyboard.SetSleep(value), ok =>
        {
            _tell(!ok ? "Клавіатура не відповіла. Натисніть на ній клавішу й спробуйте ще раз." : value == 0 ? "Клавіатура не засинатиме в цьому профілі" : $"Клавіатура засинатиме через {value} хв");
            if (!ok) _ = RefreshAsync();
        });
    }

    public async Task RefreshAsync()
    {
        Refresh();
        _model = await Task.Run(() => AsusPaired.Names().Keyboard);
        var state = _model == null ? null : await Task.Run(AsusKeyboard.Read);
        (HasMemory, Battery, _sleep) = (state != null, state?.Battery, state?.SleepMinutes ?? 0);
        if (Profiles != null) Profiles.Active = state == null ? null : await Task.Run(AsusKeyboard.ActiveProfile);
        Changed(string.Empty);
    }

    public void Refresh()
    {
        (_speed, _delay, _calmShift) = (WindowsInput.RepeatSpeed, WindowsInput.RepeatDelay, !WindowsInput.StickyKeysShortcut);
        Changed(string.Empty);
    }
}

/// <summary>What only the USB receiver of an Arctis Nova 5 can change. The headset reports the microphone, the own voice and the limit, but not the rest.</summary>
public sealed class HeadsetReceiver(Core.Models.AppSettings settings, Action save, Action<string> tell) : Observable
{
    public bool IsHere { get; private set; }
    public int? Battery { get; private set; }

    private int _sidetone = settings.HeadsetSidetone, _autoOff = settings.HeadsetAutoOff;
    private bool _limit = settings.HeadsetVolumeLimit;
    private int _muteLight = settings.HeadsetMuteLight, _gain;
    /// <summary>The present values are known, so the gain can be shown.</summary>
    public bool HasGain { get; private set; }
    public int Gain { get => _gain; set => Set(ref _gain, value, () => NovaHeadset.SetMicrophone(value), Tell); }
    public int MuteLight { get => _muteLight; set => Set(ref _muteLight, value, () => NovaHeadset.SetMuteLight(value), ok => Tell(ok, () => settings.HeadsetMuteLight = value)); }
    public int Sidetone { get => _sidetone; set => Set(ref _sidetone, value, () => NovaHeadset.SetSidetone(value), ok => Tell(ok, () => settings.HeadsetSidetone = value)); }
    public int AutoOff { get => _autoOff; set => Set(ref _autoOff, value, () => NovaHeadset.SetAutoOff(value), ok => Tell(ok, () => settings.HeadsetAutoOff = value)); }
    public bool Limit { get => _limit; set => Set(ref _limit, value, () => NovaHeadset.SetVolumeLimit(value), ok => Tell(ok, () => settings.HeadsetVolumeLimit = value)); }

    private void Tell(bool ok) => Tell(ok, null);

    private void Tell(bool ok, Action? apply)
    {
        if (ok)
        {
            apply?.Invoke();
            save();
        }
        else tell("Навушники не відповіли через приймач");
    }

    public async Task RefreshAsync()
    {
        var state = await Task.Run(NovaHeadset.Read);
        (IsHere, Battery) = (state?.IsOn == true, state?.Battery);
        var kept = IsHere ? await Task.Run(NovaHeadset.ReadSettings) : null;
        HasGain = kept != null;
        if (kept != null) (_gain, _sidetone, _limit) = (kept.Microphone, kept.Sidetone, kept.IsLimited);
        Changed(string.Empty);
    }
}
