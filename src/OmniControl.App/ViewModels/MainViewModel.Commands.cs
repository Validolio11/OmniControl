using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Threading;
using OmniControl.Core.Models;

namespace OmniControl.App.ViewModels;

// Actions shared by the main window and the tray panel.
public sealed partial class MainViewModel
{
    public ICommand PickProfile { get; private set; } = null!;
    public ICommand PickFanMode { get; private set; } = null!;
    public ICommand ApplyFans { get; private set; } = null!;
    public ICommand PickLimit { get; private set; } = null!;
    public ICommand ToggleFeature { get; private set; } = null!;
    public ICommand ToggleZone { get; private set; } = null!;
    public ICommand AllowCommands { get; private set; } = null!;
    public ICommand ToggleLights { get; private set; } = null!;
    public ICommand ApplyLight { get; private set; } = null!;
    public ICommand RefreshLight { get; private set; } = null!;
    public ICommand PickOutput { get; private set; } = null!;
    public ICommand ToggleMute { get; private set; } = null!;
    public ICommand PickEq { get; private set; } = null!;
    public ICommand RefreshDevices { get; private set; } = null!;
    public ICommand CheckDrivers { get; private set; } = null!;
    public ICommand CheckPrograms { get; private set; } = null!;
    public ICommand InstallUpdates { get; private set; } = null!;
    public ICommand CancelUpdates { get; private set; } = null!;
    public ICommand PickDriverState { get; private set; } = null!;
    public ICommand OpenTouchpad { get; private set; } = null!;
    public ICommand OpenLink { get; private set; } = null!;
    public ICommand PickInterval { get; private set; } = null!;

    private void BuildCommands()
    {
        static RelayCommand Run(Func<string, Task> action) => new(async p => await action(p?.ToString() ?? ""));
        static RelayCommand Do(Action<string> action) => new(p => action(p?.ToString() ?? ""));

        PickProfile = Run(p => p == Auto ? SetAutoAsync() : SetProfileAsync(Enum.Parse<PerformanceProfile>(p)));
        PickFanMode = Run(PickFanModeAsync);
        ApplyFans = Run(_ => ApplyFansAsync());
        AcceptBattery = Run(_ => AcceptBatteryAsync());
        PickPlugged = Run(p => PickPluggedAsync(Enum.Parse<GraphicsMode>(p)));
        PickGraphics = Do(p => Draft(Enum.Parse<GraphicsMode>(p)));
        ApplyGraphics = Run(_ => SwitchGraphicsAsync());
        PickLimit = Run(p => ApplyBatteryLimitAsync(int.Parse(p)));
        ToggleFeature = Run(p => ToggleLaptopFeatureAsync(p, p switch
        {
            "winkey" => !WinKeyLocked,
            _ => !DynamicBoostEnabled
        }));

        ToggleZone = Run(ToggleZoneAsync);
        Update = Run(_ => PressUpdateAsync());
        AllowCommands = Do(_ =>
        {
            _gigabytePlugin.AllowCommands();
            OnPropertyChanged(nameof(HasBlockedCommands));
            StatusToast = "Команди ноутбука знову дозволено";
        });
        ToggleLights = Do(_ => IsLightOn = !IsLightOn);
        ApplyLight = Run(_ => SyncAllRgbAsync());
        RefreshLight = Run(_ => RefreshRgbZonesAsync(showToast: true));

        PickOutput = Run(SetDefaultAudioAsync);
        ToggleMute = Run(id => ToggleAudioMuteAsync(id, AudioItems.FirstOrDefault(a => a.Id == id) is { IsMuted: false }));
        PickEq = Run(PickSoundAsync);
        RefreshDevices = Run(_ => Task.WhenAll(RefreshDevicesAsync(), RefreshAudioAsync(), RefreshDeviceSettingsAsync()));

        CheckDrivers = Run(_ => CheckWindowsDriverUpdatesAsync());
        CheckPrograms = Run(_ => CheckWingetUpdatesAsync());
        InstallUpdates = Run(_ => InstallSelectedDriverUpdatesAsync());
        CancelUpdates = Do(_ => _installing?.Cancel());
        PickDriverState = Do(p => DriverState = DriverState == p ? "" : p);
        OpenLink = Do(url =>
        {
            if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        });

        OpenTouchpad = Do(_ => Process.Start(new ProcessStartInfo("ms-settings:devices-touchpad") { UseShellExecute = true }));
        PickInterval = Do(p => UpdatePollingInterval(int.Parse(p)));
    }

    // ===== Fans =====

    /// <summary>Set while a manual speed or a curve is being prepared but not yet applied.</summary>
    private string? _fanDraft;
    /// <summary>One of the four profiles, the automatic one, or the steady speed or the curve of the user.</summary>
    public string FanView => _fanDraft ?? (ActiveFanMode is FanControlMode.Fixed or FanControlMode.CustomCurve ? ActiveFanMode.ToString() : ProfileView);

    /// <summary>What the fans do in the profile, for the chart.</summary>
    public IReadOnlyList<FanPoint> ProfileCurve => Drawn(ActiveProfile);
    private static FanPoint[] Drawn(PerformanceProfile profile) => OmniControl.Plugins.Gigabyte.FanTable.For(profile).Select(p => new FanPoint(p.TemperatureC, p.DutyPercent)).ToArray();

    public double? FanDuty => Fans.Count > 0 ? Fans.Average(f => f.DutyPercent) : null;
    public string FanDutyText => FanDuty is double d ? $"{d:0}%" : "—";

    private async Task PickFanModeAsync(string mode)
    {
        bool isProfile = Enum.TryParse<PerformanceProfile>(mode, out var profile);
        _fanDraft = isProfile || mode == Auto ? null : mode;
        OnPropertyChanged(nameof(FanView));
        if (isProfile) await SetProfileAsync(profile);
        else if (mode == Auto) await SetAutoAsync();
    }

    private async Task ApplyFansAsync()
    {
        string view = FanView;
        if (view == nameof(FanControlMode.CustomCurve)) await ApplyCustomFanCurveAsync();
        else await SetFanModeAsync(FanControlMode.Fixed);
        if (ActiveFanMode.ToString() == view) _fanDraft = null;
        OnPropertyChanged(nameof(FanView));
    }

    // ===== Sound =====

    public AudioItem? MainOutput => AudioItems.FirstOrDefault(a => a is { IsDefault: true, IsCapture: false })
        ?? AudioItems.FirstOrDefault(a => !a.IsCapture);

    private readonly Dictionary<string, int> _volumeTurns = new(), _balanceTurns = new();

    public async void OnVolumeMoved(AudioItem item)
    {
        int turn = _volumeTurns[item.Id] = _volumeTurns.GetValueOrDefault(item.Id) + 1;
        await Task.Delay(35);
        if (_isDisposed || _volumeTurns.GetValueOrDefault(item.Id) != turn) return;
        await _audioPlugin.SetVolumeAsync(item.Id, item.Volume);
    }

    public async void OnBalanceMoved(AudioItem item)
    {
        int turn = _balanceTurns[item.Id] = _balanceTurns.GetValueOrDefault(item.Id) + 1;
        await Task.Delay(35);
        if (_isDisposed || _balanceTurns.GetValueOrDefault(item.Id) != turn) return;
        await _audioPlugin.SetBalanceAsync(item.Id, item.Balance);
    }

    // ===== Keyboard brightness in the tray panel =====

    private DispatcherTimer? _lightDelay;

    /// <summary>Applies by itself shortly after the slider stops, because the panel has no Apply button.</summary>
    public int QuickBrightness
    {
        get => Light.IsOff || !IsLightOn ? 0 : Light.Brightness;
        set
        {
            if (value == QuickBrightness) return;
            if (Light.IsOff) Light.Effect = RgbEffectMode.Static;
            Light.Brightness = value;
            OnPropertyChanged();
            if (_lightDelay == null)
            {
                _lightDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
                _lightDelay.Tick += async (_, _) => { _lightDelay.Stop(); await SyncAllRgbAsync(everywhere: true); };
            }
            _lightDelay.Stop();
            _lightDelay.Start();
        }
    }
}
