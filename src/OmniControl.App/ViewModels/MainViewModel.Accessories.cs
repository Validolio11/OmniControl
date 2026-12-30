using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Threading;
using OmniControl.App.Controls;
using OmniControl.Core.Models;
using OmniControl.Plugins.Peripherals;
using OmniControl.Plugins.Peripherals.Audio;

namespace OmniControl.App.ViewModels;

public sealed partial class MainViewModel
{
    private AccessoryInput? _input;
    private DispatcherTimer? _accessoryTimer, _savePreferences;
    private bool _checkingNova, _checkingBattery, _idle;
    private long _nextBattery, _nextAudio;
    private NovaLink _novaLink;
    private DevicePreferences Preferences => Settings.Accessories;
    public string AccessoryTitle => DeviceView switch
    {
        "mouse" => "Кнопки й точність", "keyboard" => "Реакції й жести",
        "headset" => "Профілі Nova 5X", _ => "Керування парами"
    };
    public IReadOnlyList<GestureRow> MouseButtons { get; private set; } = [];
    public IReadOnlyList<GestureRow> TouchButtons { get; private set; } = [];
    public IReadOnlyList<AudioEqPreset> NovaPresets => EqPresets;
    public ICommand PickResponse { get; private set; } = null!;
    public ICommand ResetActions { get; private set; } = null!;
    public ICommand OpenBluetooth { get; private set; } = null!;
    public ICommand OpenAsus { get; private set; } = null!;
    public ICommand TestFlash { get; private set; } = null!;
    public string InputError { get; private set; } = "";
    public string LightFeedbackStatus => !_hidRgbPlugin.IsEnabled ? "Увімкніть модуль HID LampArray." :
        !_hidRgbPlugin.HasKeyBindings ? "Карта Falchion недоступна. Розбудіть клавіатуру й оновіть пристрої." :
        _idle ? "Світло згасло. Для відновлення поворухніть мишею." :
        "Працює поверх ефекту, застосованого до Falchion у розділі «Підсвітка». Вимкнені зони не засвічуються.";

    private void BuildAccessories()
    {
        Settings.Accessories ??= new();
        Preferences.Actions ??= new();
        if (!Enum.IsDefined(Preferences.Response)) Preferences.Response = KeyResponse.None;
        var rows = Enum.GetValues<Gesture>().Select(g => new GestureRow(g, Preferences, () => { UpdateInput(); SavePreferences(); })).ToArray();
        MouseButtons = rows.Where(r => r.Key <= Gesture.Middle).ToArray();
        TouchButtons = rows.Where(r => r.Key >= Gesture.Louder).ToArray();
        ResetActions = new RelayCommand(_ =>
        {
            foreach (var row in DeviceView == "mouse" ? MouseButtons : TouchButtons) row.Reset();
            UpdateInput();
            SavePreferences();
        });
        PickResponse = new RelayCommand(p =>
        {
            if (!Enum.TryParse<KeyResponse>(p as string, out var value)) return;
            Preferences.Response = value;
            ChangeLights();
            UpdateInput();
            OnPropertyChanged(nameof(Response));
            OnPropertyChanged(nameof(Reacts));
        });
        TestFlash = new RelayCommand(_ =>
        {
            if (!_hidRgbPlugin.FlashKeyboard()) StatusToast = "Увімкніть спалахи й застосуйте підсвітку до Falchion";
        });
        OpenBluetooth = new RelayCommand(_ =>
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { StatusToast = "Відкрийте Bluetooth у параметрах Windows"; }
        });
        OpenAsus = new RelayCommand(_ =>
        {
            // Ask Explorer to launch an installed app by its Start-menu identity.
            // Never run an arbitrary user-writable shortcut elevated.
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                foreach (dynamic app in shell.NameSpace("shell:AppsFolder").Items())
                {
                    string name = app.Name;
                    if (name is not ("ROG Omni Receiver" or "ROG OMNI RECEIVER" or "Armoury Crate" or "Armoury Crate Gear - ROG Omni Receiver")) continue;
                    string id = app.Path;
                    if (string.IsNullOrEmpty(id) || id.Contains(':') || id.Contains('"')) continue;
                    var start = new ProcessStartInfo(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
                    start.ArgumentList.Add(@"shell:AppsFolder\" + id);
                    Process.Start(start);
                    return;
                }
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException
                or System.ComponentModel.Win32Exception or ArgumentException) { }
            StatusToast = "Armoury Crate не знайдено. Відкриваю довідку ASUS";
            OpenLink.Execute("https://www.asus.com/support/faq/1050878/");
        });
    }

    private void StartAccessories()
    {
        if (_isDisposed) return;
        _input = new AccessoryInput(_hidRgbPlugin.React, Perform, text => StatusToast = text);
        _accessoryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _accessoryTimer.Tick += (_, _) => TickAccessories();
        UpdateInput();
        ScheduleAccessories();
    }

    private void UpdateInput()
    {
        if (_input == null || _isDisposed) return;
        InputError = _input.Configure(Preferences, Reacts && _hidRgbPlugin.HasKeyBindings);
        OnPropertyChanged(nameof(InputError));
        OnPropertyChanged(nameof(LightFeedbackStatus));
    }

    private async void Perform(GestureAction action)
    {
        if (_isDisposed) return;
        if (action != GestureAction.Microphone) { AccessoryInput.Send(action); return; }
        if (!_audioPlugin.IsEnabled) { StatusToast = "Модуль звуку вимкнено"; return; }
        StatusToast = await Task.Run(() => NovaAudio.ToggleMic(_audioPlugin.Voice.MicrophoneId)) switch
        {
            true => "Основний мікрофон вимкнено", false => "Основний мікрофон увімкнено", _ => "Мікрофон недоступний"
        };
        if (_isWatched && !_isDisposed) await RefreshAudioAsync();
    }

    private void StopAccessories()
    {
        _accessoryTimer?.Stop();
        _input?.Dispose();
        if (_savePreferences?.IsEnabled == true) { _savePreferences.Stop(); _settingsService.Save(); }
    }

    private void SavePreferences()
    {
        if (!_isReady || _isDisposed) return;
        if (_savePreferences == null)
        {
            _savePreferences = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _savePreferences.Tick += (_, _) => { _savePreferences.Stop(); _settingsService.Save(); };
        }
        _savePreferences.Stop();
        _savePreferences.Start();
    }

    private void ChangeLights([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        OnPropertyChanged(name);
        if (!_isReady || _isDisposed) return;
        _hidRgbPlugin.ConfigureFeedback(Preferences);
        ScheduleAccessories();
        SavePreferences();
    }

    public int PrecisionSpeed
    {
        get => Preferences.PrecisionSpeed;
        set { Preferences.PrecisionSpeed = Math.Clamp(value, 1, 20); UpdateInput(); OnPropertyChanged(); SavePreferences(); }
    }
    public bool IdleLights { get => Preferences.IdleLights; set { Preferences.IdleLights = value; ChangeLights(); } }
    public int IdleMinutes { get => Preferences.IdleMinutes; set { Preferences.IdleMinutes = Math.Clamp(value, 1, 30); ChangeLights(); } }
    public bool FlashCharge { get => Preferences.FlashCharge; set { Preferences.FlashCharge = value; _nextBattery = 0; ChangeLights(); } }
    public int FlashThreshold
    {
        get => Preferences.FlashThreshold;
        set
        {
            if (value == FlashThreshold) return;
            Preferences.FlashThreshold = Math.Clamp(value, 10, 60);
            Preferences.ChargeNotified = false;
            _nextBattery = Environment.TickCount64 + 1200;
            ChangeLights();
        }
    }
    public string Response => Preferences.Response.ToString();
    public bool Reacts => Preferences.Response != KeyResponse.None;
    public int FadeMs { get => Preferences.FadeMs; set { Preferences.FadeMs = Math.Clamp(value, 400, 2000); ChangeLights(); } }
    public bool FollowMouse { get => Preferences.FollowMouse; set { Preferences.FollowMouse = value; ChangeLights(); } }

    private void ScheduleAccessories()
    {
        if (_accessoryTimer == null) return;
        _accessoryTimer.IsEnabled = IdleLights || FlashCharge || NovaProfiles;
        TickAccessories();
    }

    private void TickAccessories()
    {
        if (_isDisposed) return;
        bool idle = IdleLights && AccessoryInput.IdleSeconds() >= Math.Clamp(IdleMinutes, 1, 30) * 60;
        if (_idle != idle)
        {
            _hidRgbPlugin.Feedback.SetIdle(_idle = idle);
            OnPropertyChanged(nameof(LightFeedbackStatus));
            if (!idle) _nextBattery = 0;
        }
        long now = Environment.TickCount64;
        if (FlashCharge && !idle && !_checkingBattery && _hidRgbPlugin.IsEnabled && now >= _nextBattery)
        {
            _nextBattery = now + 60000;
            _ = ReadFlashChargeAsync();
        }
        if (NovaProfiles && now >= _nextAudio)
        {
            _nextAudio = now + 2000;
            _ = CheckNovaAsync();
        }
    }

    private async Task ReadFlashChargeAsync()
    {
        _checkingBattery = true;
        try
        {
            var percent = await Task.Run(() => AsusPaired.List().Any(d => d is { IsKeyboard: true, Model: 0x1B06 })
                ? AsusKeyboard.Read()?.Battery : null);
            CheckFlash(percent);
        }
        finally { _checkingBattery = false; }
    }

    private void CheckFlash(int? percent)
    {
        if (!_isReady || _isDisposed || !FlashCharge) return;
        bool before = Preferences.ChargeNotified;
        if (Preferences.CheckBattery(percent, !_idle) && !_hidRgbPlugin.FlashKeyboard()) Preferences.ChargeNotified = false;
        if (before != Preferences.ChargeNotified) _settingsService.Save();
    }

    // Keep the normal EQ selection intact as the fallback when Nova isn't the heard output.
    public string NovaOutput => _novaLink switch
    {
        NovaLink.Bluetooth => "Основний вихід · Nova 5X через Bluetooth",
        NovaLink.Usb => "Основний вихід · Nova 5X через USB",
        _ => "Виберіть Nova 5X основним виходом, щоб профіль запрацював."
    };
    public bool NovaProfiles
    {
        get => Preferences.NovaProfiles;
        set { Preferences.NovaProfiles = value; NovaChanged(); ScheduleAccessories(); }
    }
    public string BluetoothEq { get => Preferences.BluetoothEq; set { if (value != null && value != BluetoothEq) { Preferences.BluetoothEq = value; NovaChanged(); } } }
    public string UsbEq { get => Preferences.UsbEq; set { if (value != null && value != UsbEq) { Preferences.UsbEq = value; NovaChanged(); } } }
    public int BluetoothMax { get => Preferences.BluetoothMax; set { Preferences.BluetoothMax = Math.Clamp(value, 5, 100); OnPropertyChanged(); SavePreferences(); } }
    public int UsbMax { get => Preferences.UsbMax; set { Preferences.UsbMax = Math.Clamp(value, 5, 100); OnPropertyChanged(); SavePreferences(); } }

    private void RememberEq(string id)
    {
        if (NovaProfiles && _novaLink == NovaLink.Bluetooth) { Preferences.BluetoothEq = id; OnPropertyChanged(nameof(BluetoothEq)); }
        else if (NovaProfiles && _novaLink == NovaLink.Usb) { Preferences.UsbEq = id; OnPropertyChanged(nameof(UsbEq)); }
        else Settings.SelectedAudioEqPreset = id;
    }

    private void NovaChanged([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        OnPropertyChanged(name);
        SavePreferences();
        if (!_isReady || _isDisposed || _novaLink == NovaLink.None) return;
        if (name == nameof(NovaProfiles) || NovaProfiles && name == (_novaLink == NovaLink.Usb ? nameof(UsbEq) : nameof(BluetoothEq)))
            ShowProfile(true);
    }

    private void ShowProfile(bool apply)
    {
        OnPropertyChanged(nameof(SelectedEqId));
        ShowGains(GainsOf(SelectedEqId));
        if (apply) _ = ApplySoundAsync();
    }

    private async Task CheckNovaAsync(bool starting = false)
    {
        if (_checkingNova || _isDisposed || !_audioPlugin.IsEnabled || !NovaProfiles && starting) return;
        _checkingNova = true;
        try
        {
            string? heard = _audioPlugin.Equalizer.TargetId;
            int bt = Preferences.Ceiling(NovaLink.Bluetooth), usb = Preferences.Ceiling(NovaLink.Usb);
            var (link, lowered) = await Task.Run(() => NovaAudio.Check(heard, bt, usb));
            if (_isDisposed || !_audioPlugin.IsEnabled) return;
            if (link != _novaLink)
            {
                string old = SelectedEqId;
                _novaLink = link;
                OnPropertyChanged(nameof(NovaOutput));
                if (old != SelectedEqId) ShowProfile(!starting);
            }
            if (lowered && _isWatched) await RefreshAudioAsync();
        }
        finally { _checkingNova = false; }
    }
}

public sealed record GestureChoice(GestureAction Id, string Name);

public sealed class GestureRow : Observable
{
    private readonly DevicePreferences _prefs;
    private readonly Action _update;
    public Gesture Key { get; }
    public string Label => AccessoryInput.GestureLabel(Key);
    public IReadOnlyList<GestureChoice> Choices { get; }
    public GestureRow(Gesture key, DevicePreferences prefs, Action update)
    {
        (Key, _prefs, _update) = (key, prefs, update);
        Choices = Enum.GetValues<GestureAction>().Where(a => a != GestureAction.Precision || key <= Gesture.Forward)
            .Select(a => new GestureChoice(a, a switch
            {
                GestureAction.Standard => "Як завжди", GestureAction.Precision => "Точність · тримати",
                GestureAction.Play => "Грати / пауза", GestureAction.Next => "Наступний трек",
                GestureAction.Previous => "Попередній трек", GestureAction.Louder => "Гучніше",
                GestureAction.Quieter => "Тихіше", GestureAction.Mute => "Вимк. / увімк. звук",
                GestureAction.Microphone => "Основний мікрофон", GestureAction.Back => "Назад",
                GestureAction.Forward => "Вперед", _ => "Без дії"
            })).ToArray();
    }
    public GestureChoice Selected
    {
        get => Choices.FirstOrDefault(c => c.Id == _prefs.Actions.GetValueOrDefault(Key)) ?? Choices[0];
        set
        {
            if (value == null || !Choices.Contains(value) || value == Selected) return;
            if (value.Id == GestureAction.Standard) Reset();
            else { _prefs.Actions[Key] = value.Id; Changed(); }
            _update();
        }
    }
    internal void Reset() { _prefs.Actions.Remove(Key); Changed(nameof(Selected)); }
}
