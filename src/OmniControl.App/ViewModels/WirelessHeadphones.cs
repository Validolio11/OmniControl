using System.Windows.Input;
using OmniControl.Plugins.Peripherals.Audio;

namespace OmniControl.App.ViewModels;

/// <summary>Headphones paired over Bluetooth: they can be called from here, and their microphone can be given up for a steady good sound.</summary>
public sealed class WirelessHeadphones : Observable
{
    private readonly Action<string> _tell;
    private readonly Func<Task> _changed;
    private WirelessHeadset? _headset;
    private bool _isBusy, _hasMicrophone;

    public WirelessHeadphones(Action<string> tell, Func<Task> changed)
    {
        (_tell, _changed) = (tell, changed);
        Connect = new RelayCommand(_ => _ = SwitchAsync(true));
        Disconnect = new RelayCommand(_ => _ = SwitchAsync(false));
    }

    public string? Name => _headset?.Name;
    public bool IsKnown => _headset != null;
    public bool IsConnected => _headset?.IsConnected == true;
    public bool CanConnect => _headset is { IsConnected: false } && !_isBusy;
    public bool CanDisconnect => IsConnected && !_isBusy;
    public bool CanChooseMicrophone => _headset?.CallIds.Count > 0;

    public ICommand Connect { get; }
    public ICommand Disconnect { get; }

    public bool HasMicrophone
    {
        get => _hasMicrophone;
        set => Set(ref _hasMicrophone, value, () => _headset is { } headset && BluetoothHeadset.SetCallMode(headset, value), ok =>
        {
            _tell(!ok ? "Windows не змінила мікрофон навушників" : value ? "Мікрофон навушників увімкнено" : "Мікрофон навушників вимкнено, звук не погіршуватиметься");
            _ = _changed();
        });
    }

    public async Task RefreshAsync()
    {
        _headset = await Task.Run(BluetoothHeadset.Find);
        _hasMicrophone = _headset?.IsCallModeOn == true;
        Changed(string.Empty);
    }

    private async Task SwitchAsync(bool on)
    {
        if (_headset is not { } headset || _isBusy) return;
        _isBusy = true;
        Changed(string.Empty);
        if (on) _tell("Під’єдную навушники…");
        bool ok = await Task.Run(() => on ? BluetoothHeadset.Connect(headset) : BluetoothHeadset.Disconnect(headset));
        _isBusy = false;
        _tell(!ok ? on ? "Навушники не відповіли. Увімкніть їх і спробуйте ще раз." : "Навушники не від’єдналися" : on ? "Навушники під’єднано" : "Навушники від’єднано");
        await _changed();
    }
}
