using System.Windows.Threading;
using Microsoft.Win32;
using OmniControl.Core.Models;
using OmniControl.Plugins.HardwareGeneric;
using OmniControl.Plugins.Peripherals;
using PowerLine = System.Windows.Forms.PowerLineStatus;

namespace OmniControl.App.ViewModels;

// Work without the charger, and the charge of wireless devices.
public sealed partial class MainViewModel
{
    /// <summary>Lights are not brighter than this while the laptop runs on its battery.</summary>
    public const int DimLight = 8;

    /// <summary>A message for the user even when no window is open: title and text.</summary>
    /// <summary>Title, text and the page that has more about it.</summary>
    public event Action<string, string, string>? Notice;

    private readonly ChargeWatch _charge = new();
    private readonly SemaphoreSlim _powerGate = new(1, 1);
    private DispatcherTimer? _powerDelay, _chargeTimer;

    public bool SaveOnBattery
    {
        get => Settings.SaveOnBattery;
        set
        {
            Settings.SaveOnBattery = value;
            _settingsService.Save();
            OnPropertyChanged();
            _ = SaveNowAsync();
        }
    }

    public bool WarnAboutCharge
    {
        get => Settings.WarnAboutCharge;
        set { Settings.WarnAboutCharge = value; _settingsService.Save(); OnPropertyChanged(); }
    }

    public bool RenewMonitor
    {
        get => Settings.RenewMonitor;
        set { Settings.RenewMonitor = value; _settingsService.Save(); OnPropertyChanged(); }
    }

    /// <summary>The quiet profile and dim lights are on because the charger is unplugged.</summary>
    public bool IsSaving { get; private set; }

    private static bool IsOnBattery => System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == PowerLine.Offline;

    private async Task WatchPowerAsync()
    {
        // A loose plug reports several changes, so wait until it settles.
        _powerDelay = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _powerDelay.Tick += (_, _) => { _powerDelay.Stop(); _ = FollowChargerAsync(IsOnBattery); };
        // A start without the charger is not a moment at which it was unplugged.
        _wasOnBattery = IsOnBattery;
        SystemEvents.PowerModeChanged += OnPowerChanged;

        _chargeTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        _chargeTimer.Tick += (_, _) => _ = CheckChargeAsync();
        _chargeTimer.Start();

        await SetOnBatteryAsync(IsOnBattery);
    }

    private async Task SaveNowAsync()
    {
        await SetOnBatteryAsync(IsOnBattery);
        await FollowHertzAsync(IsOnBattery);
    }

    private async Task FollowChargerAsync(bool onBattery)
    {
        await SetOnBatteryAsync(onBattery);
        await FollowGraphicsAsync(onBattery);
    }

    private void StopWatchingPower()
    {
        SystemEvents.PowerModeChanged -= OnPowerChanged;
        _powerDelay?.Stop();
        _chargeTimer?.Stop();
    }

    private void OnPowerChanged(object sender, PowerModeChangedEventArgs e) => System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
    {
        _powerDelay?.Stop();
        if (_isDisposed) return;
        _powerDelay?.Start();
        if (e.Mode != PowerModes.Resume) return;
        if (RenewMonitor) _ = RenewMonitorAsync();
        _ = RestoreAfterSleepAsync();
    });

    private bool _isRenewing;

    /// <summary>The computer is awake again: the external monitor may be black while Windows thinks it is on.</summary>
    private async Task RenewMonitorAsync()
    {
        if (_isRenewing) return;
        _isRenewing = true;
        try
        {
            // The card and the monitor first try by themselves.
            await Task.Delay(4000);
            var until = DateTime.UtcNow.AddMinutes(15);
            ExternalMonitor.Outcome outcome;
            // Windows does not let anyone change the screens while it is locked, so this waits for the user.
            while ((outcome = await Task.Run(ExternalMonitor.Renew)) == ExternalMonitor.Outcome.Denied && DateTime.UtcNow < until && !_isDisposed)
                await Task.Delay(2000);
            if (outcome == ExternalMonitor.Outcome.Renewed) StatusToast = "Зовнішній монітор під’єднано заново";
            else if (outcome == ExternalMonitor.Outcome.Failed) StatusToast = "Монітор не вдалося під’єднати заново. Спробуйте Win + Ctrl + Shift + B";
        }
        finally { _isRenewing = false; }
    }

    public async Task SetOnBatteryAsync(bool onBattery)
    {
        await _powerGate.WaitAsync();
        try
        {
            bool save = onBattery && SaveOnBattery;
            if (save && !IsSaving) await StartSavingAsync();
            // The profile may also be left over from a run that ended without the charger.
            else if (!save && (IsSaving || Settings.ProfileBeforeBattery != null || Settings.BeforeBattery != null)) await StopSavingAsync();
        }
        finally { _powerGate.Release(); }
    }

    private async Task StartSavingAsync()
    {
        Settings.ProfileBeforeBattery ??= ActiveProfile;
        _settingsService.Save();
        IsSaving = true;
        bool quiet = ActiveProfile == PerformanceProfile.Silent || await ApplyProfileAsync(PerformanceProfile.Silent);
        if (quiet)
        {
            ActiveProfile = PerformanceProfile.Silent;
            // The fans follow the quiet profile; the user's own rule returns with the charger.
            await RestoreFansAsync();
        }
        var kept = Settings.BeforeBattery;
        Settings.BeforeBattery = await Task.Run(() => LongBattery.Enter(kept));
        _settingsService.Save();
        await RestoreLightsAsync();
        StatusToast = "Без зарядки: ноутбук береже батарею";
        await AdviseOnGraphicsAsync();
        await PollHardwareAsync(full: true);
    }

    private bool _isAdvised;

    /// <summary>The NVIDIA card sleeps by itself when no screen needs it, and nothing saves more. Only the user can move the screen away from it.</summary>
    private async Task AdviseOnGraphicsAsync()
    {
        // A laptop with the switch gets a question instead.
        if (_isAdvised || await _gigabytePlugin.GetGraphicsAsync() != null || await Task.Run(LongBattery.IsPanelOnNvidia) != true) return;
        _isAdvised = true;
        Notice?.Invoke("NVIDIA не дає економити", "Екран ноутбука працює через неї, тому вона не спить. Якщо в панелі керування NVIDIA є «Керування режимом відображення», виберіть там «Optimus».", "battery");
    }

    private async Task StopSavingAsync()
    {
        var before = Settings.ProfileBeforeBattery ?? ActiveProfile;
        IsSaving = false;
        _litOnBattery.Clear();
        if (Settings.BeforeBattery is { } windows)
        {
            await Task.Run(() => LongBattery.Leave(windows));
            Settings.BeforeBattery = null;
            _settingsService.Save();
        }
        if (await ApplyProfileAsync(before))
        {
            ActiveProfile = before;
            await RestoreFansAsync();
            Settings.ProfileBeforeBattery = null;
            _settingsService.Save();
            StatusToast = $"Зарядку підключено: режим «{MapProfileName(before)}»";
        }
        await RestoreLightsAsync(dimmed: true);
        await PollHardwareAsync(full: true);
    }

    /// <summary>
    /// The laptop forgets the rule of its fans when it is switched off, and a profile replaces it. The chosen one is set again,
    /// and what is shown is always what the laptop has confirmed.
    /// </summary>
    private async Task RestoreFansAsync()
    {
        if (_pluginManager.GetPrimaryFanController() is not { } fans) return;
        // Without the charger the fans stay with the quiet profile, whatever was chosen for them.
        var wanted = IsSaving ? FanControlMode.Auto : Settings.LastFanMode;
        bool ok = await (wanted is FanControlMode.Auto or FanControlMode.Balanced ? fans.SetPerformanceProfileAsync(ActiveProfile) : wanted == FanControlMode.CustomCurve
            ? fans.ApplyFanCurveAsync(Settings.CustomFanCurve)
            : fans.SetFanModeAsync(wanted, Settings.LastFixedFanPercent));
        ActiveFanMode = ok ? wanted : FanControlMode.Auto;
    }

    private async Task RestoreAfterSleepAsync()
    {
        // The controller of the laptop wakes up after Windows, and the charger is looked at first.
        await Task.Delay(TimeSpan.FromSeconds(8));
        if (_isDisposed) return;
        // The laptop may have given the NVIDIA card its power back while it slept.
        await RestoreCardAsync();
        await FollowHertzAsync(IsOnBattery);
        await _powerGate.WaitAsync();
        try
        {
            if (_isDisposed) return;
            await RestoreFansAsync();
            // Devices without power forget their colours as well.
            await RestoreLightsAsync();
        }
        finally { _powerGate.Release(); }
    }

    private LightState Dimmed(LightState state) => IsSaving ? state with { Brightness = Math.Min(state.Brightness, DimLight) } : state;

    // ===== Charge of the mouse, keyboard and headphones =====

    public async Task CheckChargeAsync()
    {
        if (!WarnAboutCharge || _isDisposed) return;
        var (mouse, receiver) = await Task.Run(() => (AsusMouse.Read(), NovaHeadset.Read()));
        var (names, keyboard) = await Task.Run(() => AsusPaired.Names() is { Keyboard: not null } n ? (n, AsusKeyboard.Read()) : (default, null));
        CheckFlash(keyboard?.Battery);
        var devices = await _peripheralPlugin.ScanPeripheralsAsync();

        if (keyboard?.Battery is int k) TellCharge(names.Keyboard!, k);
        if (mouse?.Battery is int m) TellCharge("Миша ROG", m);
        if (receiver?.Battery is int r) TellCharge("Навушники", r, receiver.IsCharging);
        foreach (var d in devices.Where(d => d.Category.StartsWith("Гарнітура", StringComparison.Ordinal) || d.Category.StartsWith("Миша", StringComparison.Ordinal)))
            if (d.BatteryPercent is int p) TellCharge(ShortName(d.Name), p);
    }

    private void TellCharge(string device, int percent, bool isCharging = false)
    {
        if (_charge.ShouldTell(device, percent, isCharging))
            Notice?.Invoke($"{device}: {percent}%", percent <= ChargeWatch.Critical ? "Скоро вимкнеться, поставте на зарядку" : "Час поставити на зарядку", "devices");
    }
}
