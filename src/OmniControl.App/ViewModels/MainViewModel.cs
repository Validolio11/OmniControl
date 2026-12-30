using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using OmniControl.Core.Models;
using OmniControl.Core.Plugins;
using OmniControl.Core.Services;
using OmniControl.Plugins.Drivers;
using OmniControl.Plugins.Gigabyte;
using OmniControl.Plugins.HardwareGeneric;
using OmniControl.Plugins.Peripherals;
using OmniControl.Plugins.Rgb;

namespace OmniControl.App.ViewModels;

public sealed partial class MainViewModel : INotifyPropertyChanged, IDisposable
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private readonly SettingsService _settingsService = new();
    private readonly PluginManager _pluginManager;

    private readonly GigabyteLaptopPlugin _gigabytePlugin = new();
    private readonly GenericHardwarePlugin _genericPlugin = new();
    private readonly UniversalPeripheralsPlugin _peripheralPlugin = new();
    private readonly AudioAndEqPlugin _audioPlugin = new();
    private readonly OpenRgbSdkPlugin _openRgbPlugin = new();
    private readonly HidPeripheralRgbPlugin _hidRgbPlugin = new();
    private readonly IDriverUpdatePlugin _driverPlugin = new WindowsDriverUpdatePlugin();

    private System.Timers.Timer? _pollTimer;
    private int _polling;
    private volatile bool _isFullWanted;
    private bool _isReady, _isDisposed, _hearsEqualizer;

    private bool _isWatched;
    /// <summary>A window or the tray panel is open. Otherwise the sensors rest, and the graphics card may sleep.</summary>
    public bool IsWatched
    {
        get => _isWatched;
        set
        {
            if (value == _isWatched) return;
            _isWatched = value;
            if (!_isReady) return;
            StartPollingTimer();
            if (value) _ = PollHardwareAsync(full: true);
            else
            {
                _ = Task.Run(() => { _genericPlugin.Rest(); GC.Collect(2, GCCollectionMode.Aggressive, true, true); });
                OnNobodyLooks();
            }
        }
    }

    /// <summary>In the tray the program only waits, so it keeps no more than it needs.</summary>
    private static void GiveMemoryBack() => Task.Run(() => GC.Collect(2, GCCollectionMode.Aggressive, true, true));

    /// <summary>A command after which the computer went off is not sent any more until the user allows it.</summary>
    public bool HasBlockedCommands => _gigabytePlugin.BlockedCommands.Count > 0;
    public string BlockedCommandsText => $"Під час цих команд комп’ютер раптово вимикався: {string.Join(", ", _gigabytePlugin.BlockedCommands)}. Дозвольте їх, якщо причиною була батарея або кнопка живлення.";

    // Status & Elevation
    public bool IsAdministrator => ElevationHelper.IsAdministrator();

    private string _statusToast = "Завантаження...";
    public string StatusToast
    {
        get => _statusToast;
        set { _statusToast = value; OnPropertyChanged(); }
    }

    // Live Hardware Snapshot
    private HardwareSnapshot _snapshot = new();
    private readonly Queue<double?> _cpuSamples = new(30);
    private readonly Queue<double?> _gpuSamples = new(30);

    public HardwareSnapshot Snapshot
    {
        get => _snapshot;
        set
        {
            _snapshot = value;
            Record(_cpuSamples, value.CpuTempC);
            Record(_gpuSamples, value.GpuTempC);
            OnPropertyChanged();
            OnPropertyChanged(nameof(CpuName));
            OnPropertyChanged(nameof(GpuName));
            OnPropertyChanged(nameof(Cpu));
            OnPropertyChanged(nameof(Gpu));
            ShowGraphics();
            OnPropertyChanged(nameof(FanDuty));
            OnPropertyChanged(nameof(FanDutyText));
            OnPropertyChanged(nameof(MemoryPercent));
            OnPropertyChanged(nameof(MemoryText));
            OnPropertyChanged(nameof(MemoryUsed));
            OnPropertyChanged(nameof(MemoryTotal));
            OnPropertyChanged(nameof(MemoryTone));
            OnPropertyChanged(nameof(BatteryTone));
            OnPropertyChanged(nameof(BatteryText));
            OnPropertyChanged(nameof(BatteryHealthText));
            OnPropertyChanged(nameof(IsCharging));
            OnPropertyChanged(nameof(CurrentTemperature));
        }
    }

    // Keep time gaps for missing readings. A disconnected sensor must never look like 0 °C.
    private static void Record(Queue<double?> history, double? value)
    {
        if (history.Count == 30) history.Dequeue();
        history.Enqueue(value is double t && double.IsFinite(t) ? t : null);
    }

    public string CpuName => Snapshot.CpuName == "Unknown CPU" ? "Процесор не визначено" : Snapshot.CpuName;
    public string GpuName => Snapshot.GpuName == "Unknown GPU" ? "Відеокарту не визначено" : Snapshot.GpuName;
    public ObservableCollection<FanChannelInfo> Fans { get; } = new();
    public string FansHint => IsAdministrator ? "Немає даних" : "Потрібні права адміністратора";

    private PerformanceProfile _activeProfile = PerformanceProfile.Balanced;
    public PerformanceProfile ActiveProfile
    {
        get => _activeProfile;
        set { _activeProfile = value; OnPropertyChanged(); OnPropertyChanged(nameof(ProfileName)); OnPropertyChanged(nameof(ProfileLevel)); OnPropertyChanged(nameof(ProfileCurve)); OnPropertyChanged(nameof(FanView)); OnPropertyChanged(nameof(ProfileView)); OnPropertyChanged(nameof(AutoText)); OnPropertyChanged(nameof(HomeLevel)); }
    }

    private FanControlMode _activeFanMode = FanControlMode.Auto;
    public FanControlMode ActiveFanMode
    {
        get => _activeFanMode;
        set { _activeFanMode = value; OnPropertyChanged(); OnPropertyChanged(nameof(FanView)); }
    }

    private int _fixedFanDuty = 55;
    public int FixedFanDuty
    {
        get => _fixedFanDuty;
        set { _fixedFanDuty = Math.Clamp(value, GigabyteLaptopPlugin.LowestFixedPercent, 100); OnPropertyChanged(); }
    }

    private int _batteryChargeLimit = 80;
    public int BatteryChargeLimit
    {
        get => _batteryChargeLimit;
        set
        {
            _batteryChargeLimit = Math.Clamp(value, 60, 100);
            OnPropertyChanged();
        }
    }

    // Laptop Toggles (live switch bindings)
    private bool _winKeyLocked;
    private bool _dynamicBoostEnabled = true;

    public bool WinKeyLocked { get => _winKeyLocked; set { _winKeyLocked = value; OnPropertyChanged(); } }
    public bool DynamicBoostEnabled { get => _dynamicBoostEnabled; set { _dynamicBoostEnabled = value; OnPropertyChanged(); } }

    // The editor is a draft. Only the Apply action passes a copy to the fan plugin.
    public IReadOnlyList<FanPoint> Curve { get; private set; } = Array.Empty<FanPoint>();
    public double? CurrentTemperature => Snapshot.CpuTempC ?? Snapshot.GpuTempC;

    // Lights
    private LightDraft? _light;
    public LightDraft Light => _light ??= new(() => Settings);
    public ObservableCollection<LightZone> RgbZones { get; } = new();
    private void ShowKeyboards() => Light.Keyboards = RgbZones.Where(z => z.IsOn && z.Info.Size != null)
        .Select(z => new LightKeyboard(z.Name, z.Info.Size!.Value, z.Info.KeyLights)).ToList();

    // Peripherals & Audio
    public ObservableCollection<DeviceItem> Devices { get; } = new();
    public ObservableCollection<AudioItem> AudioItems { get; } = new();
    public ObservableCollection<AudioEqPreset> EqPresets { get; } = new();

    public string SelectedEqId => Settings.Accessories.Preset(_novaLink, Settings.SelectedAudioEqPreset);

    private string _diagnosticsOutput = string.Empty;
    public string DiagnosticsOutput
    {
        get => _diagnosticsOutput;
        set { _diagnosticsOutput = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasDiagnostics)); }
    }
    public bool HasDiagnostics => !string.IsNullOrWhiteSpace(_diagnosticsOutput);

    // Drivers & Updates
    private List<DriverItemInfo> _allDrivers = new();
    public ObservableCollection<DriverItemInfo> FilteredDrivers { get; } = new();
    public ObservableCollection<UpdateItem> AvailableUpdates { get; } = new();
    public ObservableCollection<AvailableUpdateInfo> VendorLinks { get; } = new();
    public ObservableCollection<VendorBloatwareStatus> BloatwareList { get; } = new();

    private string _driverSearchQuery = string.Empty;
    public string DriverSearchQuery
    {
        get => _driverSearchQuery;
        set { _driverSearchQuery = value; OnPropertyChanged(); ApplyDriverFilter(); }
    }

    /// <summary>"fine", "old", "broken", or empty for all drivers.</summary>
    private string _driverState = string.Empty;
    public string DriverState
    {
        get => _driverState;
        set { _driverState = value; OnPropertyChanged(); ApplyDriverFilter(); }
    }

    private bool _isDriverBusy;
    public bool IsDriverBusy
    {
        get => _isDriverBusy;
        set { _isDriverBusy = value; OnPropertyChanged(); }
    }

    private string _driverScanStatus = "";
    public string DriverScanStatus
    {
        get => _driverScanStatus;
        set { _driverScanStatus = value; OnPropertyChanged(); }
    }

    public bool HasInstallableUpdates => AvailableUpdates.Any(u => u.CanInstall);
    public bool HasAvailableUpdates => AvailableUpdates.Count > 0;

    // Settings & Plugins
    public ObservableCollection<ModuleItem> Modules { get; } = new();
    public AppSettings Settings => _settingsService.Current;
    public int PollSeconds => Settings.PollingIntervalMs switch { <= 1000 => 1, <= 3000 => 2, _ => 5 };
    public bool MinimizeToTray
    {
        get => Settings.MinimizeToTray;
        set { Settings.MinimizeToTray = value; _settingsService.Save(); OnPropertyChanged(); }
    }
    public bool StartWithWindows
    {
        get => Settings.StartWithWindows;
        set => SetAutoStart(value);
    }

    public MainViewModel()
    {
        _settingsService.Load();
        _pluginManager = new PluginManager(_settingsService);

        _pluginManager.Register(_gigabytePlugin);
        _pluginManager.Register(_genericPlugin);
        _pluginManager.Register(_peripheralPlugin);
        _pluginManager.Register(_audioPlugin);
        _pluginManager.Register(_openRgbPlugin);
        _pluginManager.Register(_hidRgbPlugin);
        _pluginManager.Register(_driverPlugin);

        RestoreSavedControls();
        BuildCommands();
        BuildSound();
        BuildDevices();
        BuildScenes();
    }

    private void RestoreSavedControls()
    {
        var s = _settingsService.Current;
        _activeProfile = s.LastProfile;
        // Quiet and full fans were modes of their own until 1.34.0. Now they are the profiles that do the same.
        if (s.LastFanMode is FanControlMode.Silent or FanControlMode.Turbo)
            (_activeProfile, s.LastProfile, s.LastFanMode) = s.LastFanMode == FanControlMode.Silent
                ? (PerformanceProfile.Silent, PerformanceProfile.Silent, FanControlMode.Auto) : (PerformanceProfile.Turbo, PerformanceProfile.Turbo, FanControlMode.Auto);
        // What was on when the program ended says nothing about now.
        _isAuto = s.IsProfileAuto;
        if (_isAuto) _activeProfile = s.LastProfile = PerformanceProfile.Balanced;
        _activeFanMode = s.LastFanMode;
        _fixedFanDuty = s.LastFixedFanPercent;
        _batteryChargeLimit = s.BatteryChargeLimit;
        Light.Load();

        var curve = s.CustomFanCurve.Count >= 5 ? s.CustomFanCurve : new AppSettings().CustomFanCurve;
        Curve = curve.Take(5).Select(p => new FanPoint(p.TemperatureC, p.DutyPercent)).ToArray();
    }

    public async Task InitializeAsync()
    {
        StatusToast = "Підключення модулів...";
        await _pluginManager.InitializeAllAsync();

        Modules.Clear();
        foreach (var p in _pluginManager.AllPlugins)
            Modules.Add(new ModuleItem(p, this));

        EqPresets.Clear();
        foreach (var eq in _audioPlugin.GetEqPresets()) EqPresets.Add(eq);
        ShowOwnSound();

        HearEqualizer();
        _hidRgbPlugin.ZonesChanged += OnLightsChanged;
        _hidRgbPlugin.ConfigureFeedback(Settings.Accessories);

        await Task.WhenAll(
            _isWatched ? PollHardwareAsync(full: true) : Task.CompletedTask,
            RestoreLightsAsync(),
            RefreshDevicesAsync(),
            RefreshAudioAsync()
        );
        if (_isDisposed) return;
        await CheckNovaAsync(starting: true);
        if (SelectedEqId != PlainSound) await ApplySoundAsync();

        _isReady = true;
        StartAccessories();
        StartSound();
        if (_gigabytePlugin.BlamedCommand is { } command)
            Notice?.Invoke("Команду вимкнено", $"Під час «{command}» комп’ютер раптово вимкнувся. Якщо це повториться або команда вже вимкнена, дозволити її знову можна в налаштуваннях.", "settings");
        await RestoreCardAsync();
        if (_isDisposed) return;
        await WatchPowerAsync();
        if (_isDisposed) return;
        await FinishBatteryModeAsync();
        await FollowHertzAsync(IsOnBattery);
        await _powerGate.WaitAsync();
        try { if (!_isDisposed) await RestoreFansAsync(); }
        finally { _powerGate.Release(); }
        if (_isDisposed) return;
        StartPollingTimer();
        WatchSituation();
        StatusToast = IsAdministrator ? "Готово" : "Для повного керування потрібні права адміністратора";
        if (IsAdministrator) _ = ShowAutoStartAsync();
        StartUpdates();
        // The charge of the wireless devices takes seconds to read, so nothing waits for it.
        await CheckChargeAsync();
        if (!_isWatched) GiveMemoryBack();

        // The list is only needed for the mark on the icon until its page is opened.
        await Task.Delay(TimeSpan.FromSeconds(20));
        if (_isWatched && !_isDisposed) await LoadDriversAsync();
    }

    private void StartPollingTimer()
    {
        _pollTimer?.Stop();
        _pollTimer?.Dispose();
        _pollTimer = null;
        if (!_isWatched || _isDisposed) return;
        _pollTimer = new System.Timers.Timer(Math.Clamp(_settingsService.Current.PollingIntervalMs, 1000, 10000));
        _pollTimer.Elapsed += async (_, _) => await PollHardwareAsync();
        _pollTimer.AutoReset = true;
        _pollTimer.Start();
    }

    public void UpdatePollingInterval(int ms)
    {
        _settingsService.Current.PollingIntervalMs = Math.Clamp(ms, 1000, 10000);
        _settingsService.Save();
        StartPollingTimer();
        OnPropertyChanged(nameof(PollSeconds));
        StatusToast = $"Оновлення датчиків: кожні {_settingsService.Current.PollingIntervalMs / 1000.0:0.#} с";
    }

    public async Task PollHardwareAsync(bool full = false)
    {
        if (full) _isFullWanted = true;
        // One reading at a time. The one that runs now sees the wish and reads everything once more.
        if (Interlocked.Exchange(ref _polling, 1) == 1) return;
        try
        {
            do
            {
                full = _isFullWanted;
                _isFullWanted = false;
                await ReadHardwareAsync(full);
            } while (_isFullWanted && !_isDisposed);
        }
        finally { Volatile.Write(ref _polling, 0); }
    }

    private async Task ReadHardwareAsync(bool full)
    {
        try
        {
            var snap = await Task.Run(() => _pluginManager.CollectHardwareSnapshotAsync(full));

            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                for (int i = 0; i < snap.Fans.Count; i++)
                {
                    var next = snap.Fans[i];
                    if (i == Fans.Count) Fans.Add(next);
                    else if (Fans[i].Name != next.Name || Fans[i].Rpm != next.Rpm || Fans[i].DutyPercent != next.DutyPercent)
                        Fans[i] = next;
                }
                while (Fans.Count > snap.Fans.Count) Fans.RemoveAt(Fans.Count - 1);

                Snapshot = snap;

                if (snap.WinKeyLocked.HasValue) WinKeyLocked = snap.WinKeyLocked.Value;
                if (snap.DynamicBoostEnabled.HasValue) DynamicBoostEnabled = snap.DynamicBoostEnabled.Value;
                if (snap.BatteryChargeLimitPercent.HasValue) BatteryChargeLimit = snap.BatteryChargeLimitPercent.Value;
            });
        }
        catch { }
    }

    // ===== Cooling & Power =====

    private async Task<bool> ApplyProfileAsync(PerformanceProfile profile)
    {
        var (plan, fans) = await TryProfileAsync(profile);
        return plan || fans;
    }

    private async Task<(bool Plan, bool Fans)> TryProfileAsync(PerformanceProfile profile)
    {
        bool plan = await _genericPlugin.SetPerformanceProfileAsync(profile);
        return (plan, _pluginManager.GetPrimaryFanController() is { } fans && await fans.SetPerformanceProfileAsync(profile));
    }

    private int _profileTurn;

    public Task SetProfileAsync(PerformanceProfile profile) => ChangeProfileAsync(profile, isAuto: false);

    private async Task ChangeProfileAsync(PerformanceProfile profile, bool isAuto)
    {
        int turn = ++_profileTurn;
        var before = Settings.LastProfile;
        // The laptop needs a moment, and the click is answered at once.
        ActiveProfile = profile;
        IsAuto = isAuto;
        bool plan, fans;
        await _powerGate.WaitAsync();
        try
        {
            // Of several quick clicks only the last one is carried out.
            if (turn != _profileTurn || _isDisposed) return;
            (plan, fans) = await TryProfileAsync(profile);
            if (plan || fans)
            {
                // The user's own choice also stays when the charger comes back.
                if (IsSaving) Settings.ProfileBeforeBattery = isAuto ? PerformanceProfile.Balanced : profile;
                Settings.LastProfile = profile;
                Settings.IsProfileAuto = isAuto;
                // The fans go with the profile. Another rule can be chosen for them after it, on their own page.
                Settings.LastFanMode = ActiveFanMode = FanControlMode.Auto;
                _settingsService.Save();
            }
            else if (turn == _profileTurn) (ActiveProfile, IsAuto) = (before, Settings.IsProfileAuto);
        }
        finally { _powerGate.Release(); }
        if (turn != _profileTurn) return;

        StatusToast = !plan && !fans ? "Потрібні права адміністратора для зміни профілю"
            : fans && GigabyteLaptopPlugin.IsRivalRunning ? $"«{MapProfileName(profile)}» увімкнено, але Gigabyte Control Center теж керує вентиляторами"
            : isAuto && (fans || !IsAdministrator) ? "Режим обирається сам"
            : fans || !IsAdministrator ? $"Профіль «{MapProfileName(profile)}» увімкнено"
            : $"«{MapProfileName(profile)}» увімкнено, але вентилятори не відповіли";
        await PollHardwareAsync(full: true);
    }

    private static string MapProfileName(PerformanceProfile p) => p switch
    {
        PerformanceProfile.Silent => "Тихий",
        PerformanceProfile.Balanced => "Баланс",
        PerformanceProfile.Performance => "Ігровий",
        PerformanceProfile.Turbo => "Турбо",
        _ => p.ToString()
    };

    public async Task SetFanModeAsync(FanControlMode mode)
    {
        var primary = _pluginManager.GetPrimaryFanController();
        int duty = FixedFanDuty;
        // Not in the middle of a change of the profile or of the charger.
        await _powerGate.WaitAsync();
        bool ok;
        try { ok = primary != null && await (mode == FanControlMode.Auto ? primary.SetPerformanceProfileAsync(ActiveProfile) : primary.SetFanModeAsync(mode, duty)); }
        finally { _powerGate.Release(); }
        ActiveFanMode = ok ? mode : _activeFanMode;
        if (ok)
        {
            if (mode != FanControlMode.Auto) IsAuto = Settings.IsProfileAuto = false;
            Settings.LastFanMode = mode;
            Settings.LastFixedFanPercent = duty;
            _settingsService.Save();
        }

        StatusToast = ok
            ? mode switch
            {
                FanControlMode.Fixed => $"Швидкість вентиляторів — {duty}%",
                FanControlMode.Silent => "Вентилятори працюють тихо",
                FanControlMode.Turbo => "Максимальна швидкість вентиляторів",
                _ => $"Вентилятори за режимом «{MapProfileName(ActiveProfile)}»"
            }
            : "Ноутбук не прийняв режим вентиляторів";
        await PollHardwareAsync(full: true);
    }

    public async Task ApplyCustomFanCurveAsync()
    {
        var points = Curve.Select(p => new FanCurvePoint(p.Temperature, p.Duty)).ToList();
        _settingsService.Current.CustomFanCurve = points;
        _settingsService.Save();

        var primary = _pluginManager.GetPrimaryFanController();
        await _powerGate.WaitAsync();
        bool ok;
        try { ok = primary is { SupportsFanCurve: true } && await primary.ApplyFanCurveAsync(points); }
        finally { _powerGate.Release(); }
        if (ok)
        {
            IsAuto = Settings.IsProfileAuto = false;
            ActiveFanMode = FanControlMode.CustomCurve;
            Settings.LastFanMode = ActiveFanMode;
            _settingsService.Save();
        }
        StatusToast = ok
            ? "Криву вентиляторів застосовано"
            : "Криву збережено, але не застосовано. Перевірте доступ і підтримку пристрою.";
        await PollHardwareAsync(full: true);
    }

    public async Task ApplyBatteryLimitAsync(int percent)
    {
        BatteryChargeLimit = percent;
        _settingsService.Current.BatteryChargeLimit = percent;
        _settingsService.Save();

        var primary = _pluginManager.GetPrimaryFanController();
        bool ok = primary != null && await primary.SetBatteryChargeLimitAsync(percent);
        StatusToast = ok
            ? (percent >= 100 ? "Ліміт заряду вимкнено (100%)" : $"Ліміт заряду встановлено на {percent}%")
            : "Ноутбук не підтвердив ліміт заряду";
        await PollHardwareAsync(full: true);
    }

    public async Task ToggleLaptopFeatureAsync(string feature, bool value)
    {
        var primary = _pluginManager.GetPrimaryFanController();
        if (primary == null) return;

        bool ok = feature switch
        {
            "winkey" => await primary.SetWinKeyLockAsync(value),
            "dynboost" => await primary.SetDynamicBoostAsync(value),
            _ => false
        };

        StatusToast = ok
            ? "Налаштування оновлено"
            : "Ноутбук не прийняв команду";
        await PollHardwareAsync(full: true);
    }

    // ===== RGB =====

    public async Task RefreshRgbZonesAsync(bool showToast = false)
    {
        var found = await Task.WhenAll(_pluginManager.AllPlugins.Where(p => p.IsEnabled).OfType<ILightingPlugin>().Select(p => p.GetZonesAsync()));
        var off = RgbZones.Where(z => !z.IsOn).Select(z => z.Id).ToHashSet();
        RgbZones.Clear();
        foreach (var z in found.SelectMany(z => z))
        {
            var zone = new LightZone(z, !off.Contains(z.Id), Settings.LightZones.GetValueOrDefault(z.Id), !IsDark(z.Id));
            if (z.Size != null) zone.PropertyChanged += (_, _) => ShowKeyboards();
            RgbZones.Add(zone);
        }
        ShowKeyboards();
        OnPropertyChanged(nameof(IsWindowsLightOn));
        OnPropertyChanged(nameof(LightRival));
        OnPropertyChanged(nameof(HasLightRival));
        if (Reacts) UpdateInput();
        OnPropertyChanged(nameof(LightFeedbackStatus));

        if (showToast)
            StatusToast = RgbZones.Count > 0 ? $"Пристроїв із підсвіткою: {RgbZones.Count}" : "Пристроїв із підсвіткою не знайдено";
    }

    /// <summary>The same switch as in the personalization settings of Windows.</summary>
    public bool IsWindowsLightOn
    {
        get => WindowsLighting.IsOn;
        set
        {
            WindowsLighting.IsOn = value;
            StatusToast = value ? "Windows може змінювати колір миші та клавіатури" : "Освітлення Windows вимкнено";
            OnPropertyChanged();
            // Windows lets go of the devices in its own time; then the colours of this program come back.
            _ = Task.Delay(1500).ContinueWith(_ => OnLightsChanged());
        }
    }

    /// <summary>Another program that fights for the same colours.</summary>
    public string LightRival => RgbZones.Select(z => z.Info.Rival).FirstOrDefault(r => r != null) is { } name ? $"{name} теж змінює колір" : "";
    public bool HasLightRival => LightRival.Length > 0;

    private static readonly LightState Dark = new("#000000", 0, RgbEffectMode.Off);
    private LightState LastLight => new(Settings.LastRgbHex, Settings.LastRgbBrightness, Settings.LastRgbEffect)
    {
        Speed = Settings.LightSpeeds.GetValueOrDefault(Settings.LastRgbEffect),
        Look = Settings.LightLooks.GetValueOrDefault(Settings.LastRgbEffect)
    };

    private Task<bool> ApplyLightAsync(string zoneId, LightState state)
    {
        if (IsDark(zoneId)) state = Dark;
        // A newly discovered device can inherit the global colour when it wakes up.
        else if (LightingPattern.IsSoftware(state.Effect) && RgbZones.FirstOrDefault(z => z.Id == zoneId)?.Supports(state.Effect) != true)
            state = state.Plain() with { Effect = RgbEffectMode.Static };
        return Task.Run(async () =>
        {
            foreach (var plugin in _pluginManager.GetActive<ILightingPlugin>())
                if (await plugin.ApplyZoneAsync(zoneId, state)) return true;
            return false;
        });
    }

    /// <summary>Lights of the laptop the user has switched on although it runs on its battery.</summary>
    private readonly HashSet<string> _litOnBattery = new();

    /// <summary>Switched off by the user, or the light at the back while the battery has to last. The keys only get dim: they are needed in the dark.</summary>
    private bool IsDark(string zoneId)
        => Settings.DarkZones.Contains(zoneId) || IsSaving && zoneId == "gb_lightbar" && !_litOnBattery.Contains(zoneId);

    /// <summary>Switches one device off or on and leaves the others alone.</summary>
    private async Task ToggleZoneAsync(string zoneId)
    {
        // While all lights are off, one device changes what the others do.
        bool isAlone = !Settings.AreLightsOff;
        bool isLit = IsDark(zoneId);
        Settings.DarkZones.Remove(zoneId);
        if (isLit) { _litOnBattery.Add(zoneId); WakeLights(); }
        else { _litOnBattery.Remove(zoneId); Settings.DarkZones.Add(zoneId); }
        _settingsService.Save();
        string name = RgbZones.FirstOrDefault(z => z.Id == zoneId)?.Name ?? "";
        if (isAlone)
        {
            // The others are left as they are, or every one of them would blink.
            await RefreshRgbZonesAsync();
            await ApplyLightAsync(zoneId, Dimmed(Settings.LightZones.GetValueOrDefault(zoneId) ?? LastLight));
        }
        else await RestoreLightsAsync();
        StatusToast = isLit ? $"{name}: увімкнено" : $"{name}: вимкнено";
    }

    /// <summary>Devices forget the colour when they are unplugged, and effects are drawn only while the program runs.</summary>
    private async Task RestoreLightsAsync(bool dimmed = false)
    {
        await RefreshRgbZonesAsync();
        if (Settings.AreLightsOff)
        {
            var ids = RgbZones.Select(z => z.Id).ToList();
            // The bar of the laptop copies the keyboard, so it comes last.
            await Task.WhenAll(ids.Where(id => id != "gb_lightbar").Select(id => ApplyLightAsync(id, Dark)));
            if (ids.Contains("gb_lightbar")) await ApplyLightAsync("gb_lightbar", Dark);
            return;
        }
        // A device without a colour of its own is changed only to dim it and to undo that.
        var last = Settings.LastRgbHex != new AppSettings().LastRgbHex && (IsSaving || dimmed)
            ? LastLight : null;
        var known = RgbZones.Select(z => (z.Id, State: Settings.LightZones.GetValueOrDefault(z.Id) ?? last ?? (z.IsLit ? null : Dark))).Where(z => z.State != null).ToList();
        await Task.WhenAll(known.Where(z => z.Id != "gb_lightbar").Select(z => ApplyLightAsync(z.Id, Dimmed(z.State!))));
        foreach (var (id, state) in known.Where(z => z.Id == "gb_lightbar")) await ApplyLightAsync(id, Dimmed(state!));
    }

    /// <summary>One switch for the light of all devices. Colours and effects come back as they were.</summary>
    public bool IsLightOn { get => !Settings.AreLightsOff; set => _ = SetLightsAsync(value); }

    private async Task SetLightsAsync(bool on)
    {
        Settings.AreLightsOff = !on;
        _settingsService.Save();
        OnPropertyChanged(nameof(IsLightOn));
        await RestoreLightsAsync();
        StatusToast = on ? "Підсвітку ввімкнено" : "Підсвітку вимкнено на всіх пристроях";
    }

    /// <summary>Choosing a new light is also a wish to see it.</summary>
    private void WakeLights()
    {
        if (!Settings.AreLightsOff) return;
        Settings.AreLightsOff = false;
        OnPropertyChanged(nameof(IsLightOn));
    }

    private void OnLightsChanged() => System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => RestoreLightsAsync());

    public async Task SyncAllRgbAsync(bool everywhere = false)
    {
        var state = Light.State;
        var chosen = RgbZones.Where(z => everywhere || z.IsOn).ToList();
        if (chosen.Count == 0)
        {
            StatusToast = RgbZones.Count == 0 ? "Пристроїв із підсвіткою не знайдено" : "Позначте хоча б один пристрій";
            return;
        }

        int skipped = chosen.RemoveAll(z => !z.Supports(state.Effect));
        if (chosen.Count == 0)
        {
            StatusToast = "Вибрані пристрої підтримують лише базові режими";
            return;
        }

        WakeLights();
        Light.Save();
        // Choosing a light for the laptop is a wish to see it, with or without the charger.
        foreach (var zone in chosen) _litOnBattery.Add(zone.Id);
        // The case of the laptop copies the keyboard while that runs an effect, so it comes after it.
        chosen = chosen.OrderBy(z => z.Id == "gb_lightbar").ToList();
        LightState ForZone(LightZone zone) => zone.Info.SupportsSoftwareEffects ? state : state.Plain();
        var first = Task.WhenAll(chosen.Where(z => z.Id != "gb_lightbar").Select(z => ApplyLightAsync(z.Id, ForZone(z))));
        var results = (await first).ToList();
        if (chosen[^1].Id == "gb_lightbar") results.Add(await ApplyLightAsync("gb_lightbar", ForZone(chosen[^1])));
        foreach (var (zone, ok) in chosen.Zip(results))
            if (ok) Settings.LightZones[zone.Id] = ForZone(zone);
        _settingsService.Save();
        await RefreshRgbZonesAsync();

        var silent = chosen.Zip(results).Where(r => !r.Second).Select(r => r.First.Name).ToList();
        bool isOff = state.Effect == RgbEffectMode.Off || state.Brightness == 0;
        bool switchedOff = !isOff && chosen.Any(z => IsDark(z.Id));
        StatusToast = silent.Count > 0 ? $"Не відповідає: {string.Join(", ", silent)}"
            : switchedOff ? "Збережено. Вимкнені пристрої лишаються темними."
            : skipped > 0 ? $"Режим застосовано до сумісних пристроїв ({chosen.Count}). Пропущено {skipped}."
            : isOff ? "Підсвітку вимкнено" : $"Підсвітку змінено, пристроїв: {chosen.Count}";
    }

    // ===== Peripherals & Audio =====

    public async Task RefreshDevicesAsync()
    {
        var devices = await _peripheralPlugin.ScanPeripheralsAsync();
        Devices.Clear();
        foreach (var d in devices) Devices.Add(new DeviceItem(d, this));
        OnPropertyChanged(nameof(DeviceBattery));
        NameDevices();
    }

    public async Task RefreshAudioAsync()
    {
        if (!_audioPlugin.IsEnabled)
        {
            AudioItems.Clear();
            ShowSound();
            OnPropertyChanged(nameof(MainOutput));
            OnPropertyChanged(nameof(Headphones));
            OnPropertyChanged(nameof(HeadphonesName));
            OnPropertyChanged(nameof(Microphone));
            NameDevices();
            return;
        }
        _sounds = await _audioPlugin.GetAudioEndpointsAsync();
        LearnSound();
        AudioItems.Clear();
        foreach (var ep in _sounds.OrderBy(e => e.IsCapture).ThenByDescending(e => e.IsDefault))
            AudioItems.Add(new AudioItem(ep, this));
        ShowSound();
        OnPropertyChanged(nameof(MainOutput));
        OnPropertyChanged(nameof(Headphones));
        OnPropertyChanged(nameof(HeadphonesName));
        OnPropertyChanged(nameof(Microphone));
        NameDevices();
    }

    public async Task RunPeripheralDiagnosticsAsync(string deviceId)
    {
        DiagnosticsOutput = _peripheralPlugin.IsEnabled ? await _peripheralPlugin.RunDiagnosticsAsync(deviceId) : "Модуль периферії вимкнено.";
    }

    public async Task SetDefaultAudioAsync(string endpointId)
    {
        // The main device is the first of its queue, or the next change would take the sound away from it.
        await PlaceSoundAsync(endpointId, Settings.SoundMicrophones.Any(q => q.Id == endpointId), 0);
    }

    public async Task ToggleAudioMuteAsync(string endpointId, bool muted)
    {
        await _audioPlugin.SetMuteAsync(endpointId, muted);
        await RefreshAudioAsync();
    }

    // ===== Drivers & Updates =====

    private bool _driversOpened;

    /// <summary>The first visit also looks for new versions, which takes up to a minute.</summary>
    private async Task OpenDriversAsync()
    {
        if (_driversOpened || !_driverPlugin.IsEnabled) return;
        _driversOpened = true;
        try
        {
            await Task.WhenAll(LoadDriversAsync(), LoadVendorsAsync(), CheckWindowsDriverUpdatesAsync());
        }
        catch
        {
            _driversOpened = false;
            throw;
        }
    }

    private Task? _loadingDrivers;
    private Task LoadDriversAsync(bool again = false)
    {
        if (!_driverPlugin.IsEnabled) return Task.CompletedTask;
        if (again || _loadingDrivers == null || _loadingDrivers.IsFaulted || _loadingDrivers.IsCanceled) _loadingDrivers = Load();
        return _loadingDrivers;

        async Task Load()
        {
            _allDrivers = (await _driverPlugin.ScanInstalledDriversAsync()).ToList();
            ApplyDriverFilter();
            CountDrivers();
        }
    }

    private async Task LoadVendorsAsync()
    {
        var links = _driverPlugin.GetVendorManualLinksAsync();
        var programs = _driverPlugin.ScanVendorBloatwareAsync();
        VendorLinks.Clear();
        foreach (var l in await links) VendorLinks.Add(l);
        BloatwareList.Clear();
        foreach (var b in await programs) BloatwareList.Add(b);
    }

    private void ApplyDriverFilter()
    {
        FilteredDrivers.Clear();
        var q = _driverSearchQuery.Trim();
        var items = string.IsNullOrWhiteSpace(q)
            ? _allDrivers
            : _allDrivers.Where(d =>
                d.DeviceName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                d.DeviceClass.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                d.Manufacturer.Contains(q, StringComparison.OrdinalIgnoreCase));

        foreach (var item in items)
            if (_driverState switch
                {
                    "fine" => !item.HasProblem && !item.IsOutdatedHint,
                    "old" => !item.HasProblem && item.IsOutdatedHint,
                    "broken" => item.HasProblem,
                    _ => true
                })
                FilteredDrivers.Add(item);
    }

    private void ShowUpdates(IEnumerable<AvailableUpdateInfo> updates, bool fromStart = false)
    {
        if (fromStart) AvailableUpdates.Clear();
        foreach (var u in updates) AvailableUpdates.Add(new UpdateItem(u));
        UpdatesChanged();
    }

    private void UpdatesChanged()
    {
        OnPropertyChanged(nameof(DriversNeedLook));
        OnPropertyChanged(nameof(HasAvailableUpdates));
        OnPropertyChanged(nameof(HasInstallableUpdates));
    }

    public async Task CheckWindowsDriverUpdatesAsync()
    {
        if (IsDriverBusy) return;
        if (!_driverPlugin.IsEnabled) { DriverScanStatus = "Модуль драйверів вимкнено"; return; }
        IsDriverBusy = true;
        DriverScanStatus = "Пошук нових драйверів…";
        ShowUpdates(Array.Empty<AvailableUpdateInfo>(), fromStart: true);
        var problems = new List<string>();

        using var search = StartSearch(TimeSpan.FromMinutes(5));

        // Both sources are asked at once, and each shows its finds as soon as it answers.
        async Task Ask(string source, Func<CancellationToken, Task<IReadOnlyList<AvailableUpdateInfo>>> question)
        {
            try { ShowUpdates(await question(search.Token)); }
            // However one source fails, the other one still has its say.
            catch (Exception)
            {
                problems.Add(source);
            }
        }
        try
        {
            await Task.WhenAll(Ask("NVIDIA", _driverPlugin.CheckGraphicsDriverAsync), Ask("Windows Update", stop => _driverPlugin.CheckWindowsUpdatesAsync(cancellationToken: stop)));
            if (_isDisposed) return;
            DriverScanStatus = problems.Count > 0 ? $"Немає відповіді: {string.Join(", ", problems)}"
                : AvailableUpdates.Count == 0 ? $"Нових драйверів немає. Перевірено о {DateTime.Now:HH:mm}"
                : $"Нових драйверів: {AvailableUpdates.Count}";
        }
        finally
        {
            IsDriverBusy = false;
        }
    }

    private CancellationTokenSource? _search;

    /// <summary>One search at a time. It ends with the program and after a reasonable while.</summary>
    private CancellationTokenSource StartSearch(TimeSpan limit) => _search = new CancellationTokenSource(limit);

    private CancellationTokenSource? _installing;
    public bool IsInstalling => _installing != null;

    public async Task InstallSelectedDriverUpdatesAsync()
    {
        var chosen = AvailableUpdates.Where(u => u.CanInstall && u.IsSelected).ToList();
        if (chosen.Count == 0)
        {
            StatusToast = "Позначте хоча б один драйвер";
            return;
        }
        if (IsDriverBusy) return;

        IsDriverBusy = true;
        _installing = new CancellationTokenSource();
        OnPropertyChanged(nameof(IsInstalling));
        try
        {
            int done = 0;
            foreach (var item in chosen)
            {
                if (_installing.IsCancellationRequested) break;
                DriverScanStatus = $"Драйвер {++done} з {chosen.Count}";
                item.Show(UpdateStage.Working, "Завантаження");
                var progress = new Progress<DriverProgress>(p =>
                {
                    if (item.Stage == UpdateStage.Working) item.Show(UpdateStage.Working, p.Percent is int n ? $"{p.Step} {n}%" : p.Step, p.Percent ?? 0);
                });
                var (ok, message) = await _driverPlugin.InstallUpdateAsync(item.Info, progress, _installing.Token);
                item.Show(ok ? UpdateStage.Done : UpdateStage.Failed, message);
            }
            int installed = chosen.Count(u => u.Stage == UpdateStage.Done);
            DriverScanStatus = $"Встановлено {installed} з {chosen.Count}";
            if (installed > 0) await LoadDriversAsync(again: true);
        }
        finally
        {
            _installing.Dispose();
            _installing = null;
            IsDriverBusy = false;
            OnPropertyChanged(nameof(IsInstalling));
            UpdatesChanged();
        }
    }

    public async Task CheckWingetUpdatesAsync()
    {
        if (IsDriverBusy) return;
        if (!_driverPlugin.IsEnabled) { DriverScanStatus = "Модуль драйверів вимкнено"; return; }
        IsDriverBusy = true;
        DriverScanStatus = "Пошук оновлень програм…";
        try
        {
            using var search = StartSearch(TimeSpan.FromMinutes(2));
            var upgrades = await _driverPlugin.CheckWingetUpgradesAsync(search.Token);
            ShowUpdates(upgrades, fromStart: true);
            DriverScanStatus = upgrades.Count == 0 ? "Оновлень програм немає" : $"Оновлень програм: {upgrades.Count}";
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { DriverScanStatus = "winget не відповідає"; }
        finally
        {
            IsDriverBusy = false;
        }
    }

    public async Task TogglePluginAsync(string pluginId, bool enabled)
    {
        await _pluginManager.SetPluginEnabledAsync(pluginId, enabled);
        StatusToast = enabled ? "Модуль увімкнено" : "Модуль вимкнено";
        if (pluginId == _audioPlugin.Id)
        {
            HearEqualizer();
            if (enabled) await ApplySoundAsync();
            else
            {
                if (_hearsEqualizer) await _audioPlugin.Equalizer.TurnOffAsync();
                _voiceState = await _audioPlugin.Voice.FollowAsync(null);
                await _audioPlugin.Calm.FollowAsync(null);
            }
            if (enabled && _soundWatch != null) await FollowSoundAsync();
        }
        if (enabled) await Task.WhenAll(RestoreLightsAsync(), RefreshDevicesAsync(), RefreshAudioAsync());
        if (pluginId == _hidRgbPlugin.Id) UpdateInput();
        await PollHardwareAsync(full: true);
    }

    private void HearEqualizer()
    {
        if (_hearsEqualizer || !_audioPlugin.IsEnabled) return;
        _hearsEqualizer = true;
        _audioPlugin.Equalizer.Changed += OnEqualizerChanged;
    }

    public void SetAutoStart(bool enable)
    {
        var (ok, msg) = AutoStart.Set(enable);
        if (ok)
        {
            _settingsService.Current.StartWithWindows = enable;
            _settingsService.Save();
        }
        OnPropertyChanged(nameof(StartWithWindows));
        StatusToast = msg;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        StopAccessories();
        StopSound();
        _updateTimer?.Stop();
        _lightDelay?.Stop();
        if (_gainsSaver?.IsEnabled == true) { _gainsSaver.Stop(); _settingsService.Save(); }
        if (_hearsEqualizer) { _audioPlugin.Equalizer.Changed -= OnEqualizerChanged; _hearsEqualizer = false; }
        _installing?.Cancel();
        try { _search?.Cancel(); } catch (ObjectDisposedException) { }
        StopWatchingPower();
        _lookTimer?.Stop();
        _hidRgbPlugin.ZonesChanged -= OnLightsChanged;
        _pollTimer?.Stop();
        _pollTimer?.Dispose();
        _updater.Dispose();
        _pluginManager.Dispose();
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

public sealed class FanPoint(int temperature, int duty) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public int Temperature { get; } = Math.Clamp(temperature, 30, 100);
    // The laptop is never left without air, so lower than this nothing can be drawn.
    private int _duty = Math.Clamp(duty, FanTable.Lowest, 100);
    public int Duty
    {
        get => _duty;
        set
        {
            int next = Math.Clamp(value, FanTable.Lowest, 100);
            if (next == _duty) return;
            _duty = next;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Duty)));
        }
    }
}
