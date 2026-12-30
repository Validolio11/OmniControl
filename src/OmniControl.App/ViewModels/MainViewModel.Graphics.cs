using System.Windows.Input;
using OmniControl.Core.Models;
using OmniControl.Plugins.HardwareGeneric;

namespace OmniControl.App.ViewModels;

// Which card the laptop works with. The commands are those of Gigabyte Control Center.
public sealed partial class MainViewModel
{
    private readonly INvidiaCard _card = new NvidiaCard();
    private readonly ILaptopPanel _panel = new LaptopPanel();
    private readonly SemaphoreSlim _graphicsGate = new(1, 1);
    private GraphicsMode? _graphicsDraft;

    public ICommand PickGraphics { get; private set; } = null!;
    public ICommand ApplyGraphics { get; private set; } = null!;
    public ICommand AcceptBattery { get; private set; } = null!;

    /// <summary>How long the laptop and Windows get to follow. The first one is also what the BIOS guard needs to see that the power stayed.</summary>
    internal static TimeSpan BeforeRestart = TimeSpan.FromSeconds(3), CardStep = TimeSpan.FromSeconds(1);

    public string GraphicsView => (_graphicsDraft ?? Snapshot.Graphics)?.ToString() ?? "";
    public bool HasGraphics => Snapshot.Graphics != null;
    /// <summary>The ring around the temperature: the more of the graphics works, the fuller. Without the switch it shows the profile.</summary>
    public int HomeLevels => HasGraphics ? 3 : 4;
    public double HomeLevel => Snapshot.Graphics switch { GraphicsMode.Nvidia => 3, GraphicsMode.Balanced => 2, GraphicsMode.Saving => 1, _ => ProfileLevel };
    public bool IsGraphicsWaiting => _graphicsDraft is { } draft && draft != Snapshot.Graphics;
    public string GraphicsAction => IsGraphicsWaiting && NeedsRestart(Snapshot.Graphics, _graphicsDraft) ? "Перезапустити" : "Застосувати";

    /// <summary>The panel is moved between the cards only while the laptop starts. The power of the card changes at any time.</summary>
    public static bool NeedsRestart(GraphicsMode? from, GraphicsMode? to) => from != to && (from == GraphicsMode.Nvidia || to == GraphicsMode.Nvidia);

    private void Draft(GraphicsMode? mode)
    {
        _graphicsDraft = mode;
        ShowGraphics();
    }

    private void ShowGraphics()
    {
        OnPropertyChanged(nameof(GraphicsView));
        OnPropertyChanged(nameof(HasGraphics));
        OnPropertyChanged(nameof(HomeLevels));
        OnPropertyChanged(nameof(HomeLevel));
        OnPropertyChanged(nameof(IsGraphicsWaiting));
        OnPropertyChanged(nameof(GraphicsAction));
    }

    public async Task SwitchGraphicsAsync(bool forBattery = false)
    {
        if (_graphicsDraft is not { } to || !await _graphicsGate.WaitAsync(0)) return;
        try
        {
            // In the tray the last reading may be old, and the wrong one would cut the power of a card with a picture on it.
            var from = await _gigabytePlugin.GetGraphicsAsync();
            if (from == null || from == to) return;
            Settings.IsCardOffForBattery = forBattery && to == GraphicsMode.Saving;
            Settings.IsCardOffWanted = false;
            if (NeedsRestart(from, to)) await RestartWithAsync(from.Value, to);
            else if (to == GraphicsMode.Saving) await CardOffAsync();
            else StatusToast = await CardOnAsync() ? "NVIDIA увімкнено" : "NVIDIA не вмикається. Перезапустіть комп’ютер";
        }
        finally
        {
            Draft(null);
            _graphicsGate.Release();
        }
        await FollowHertzAsync(IsOnBattery);
        await PollHardwareAsync(full: true);
    }

    private async Task RestartWithAsync(GraphicsMode from, GraphicsMode to)
    {
        StatusToast = "Перемикаю відеокарту…";
        // The BIOS would start with a picture on a card without power.
        if (from == GraphicsMode.Saving && !await CardOnAsync()) { StatusToast = "NVIDIA не вмикається. Перезапустіть комп’ютер"; return; }
        if (!await _gigabytePlugin.SetGraphicsAsync(to == GraphicsMode.Nvidia)) { StatusToast = "Ноутбук не прийняв режим відеокарти"; return; }
        // The panel leaves the card while the laptop starts; only then may its power go.
        Settings.IsCardOffWanted = to == GraphicsMode.Saving;
        _settingsService.Save();
        await Task.Delay(BeforeRestart);
        StatusToast = _card.Restart() ? "Перезапуск…" : "Перезапустіть комп’ютер, щоб режим змінився";
    }

    private async Task CardOffAsync()
    {
        if (_card.HoldsScreen != false)
        {
            // Said outside of the window too: the question is answered without opening it.
            StatusToast = "NVIDIA дає картинку на монітор";
            Notice?.Invoke("NVIDIA лишилася ввімкненою", "Через неї працює монітор на HDMI. Від’єднайте його або перемкніть на USB-C і виберіть «Батарея» на головній.", Home);
            return;
        }
        StatusToast = "Вимикаю NVIDIA…";
        // The sensors of this program use the card as well.
        await Task.Run(() => _genericPlugin.LeaveCard(true));
        try
        {
            // Gigabyte ends these programs by force. Here the user closes them, so nothing unsaved is lost.
            if (await _card.UsersAsync() is not { } users) { StatusToast = "Не вдалося дізнатися, хто користується NVIDIA"; return; }
            if (users.Count > 0)
            {
                StatusToast = "NVIDIA зайнята";
                Notice?.Invoke("NVIDIA зайнята", $"Закрийте й спробуйте ще раз: {string.Join(", ", users)}.", Home);
                return;
            }
            Settings.IsCardOff = true;
            _settingsService.Save();
            await _card.SetHelperAsync(false);
            if (await _gigabytePlugin.SetCardPowerAsync(false) && await WaitForCardAsync(present: false)) { StatusToast = "NVIDIA вимкнено"; return; }
            await CardOnAsync();
            StatusToast = "NVIDIA не вимкнулася, усе лишилося як було";
        }
        finally { await Task.Run(() => _genericPlugin.LeaveCard(false)); }
    }

    private async Task<bool> CardOnAsync()
    {
        bool ok = await _gigabytePlugin.SetCardPowerAsync(true);
        await Task.Delay(CardStep);
        await _card.FindDevicesAsync();
        ok = await WaitForCardAsync(present: true) && ok;
        await _card.SetHelperAsync(true);
        if (ok) ForgetCardOff();
        await Task.Run(() => _genericPlugin.LeaveCard(false));
        return ok;
    }

    private async Task<bool> WaitForCardAsync(bool present)
    {
        for (int i = 0; i < 15; i++)
        {
            if (await Task.Run(() => _card.IsPresent) == present) return true;
            await Task.Delay(CardStep);
        }
        return false;
    }

    // ===== Without the charger =====

    /// <summary>The charger was unplugged: the window asks, nothing happens by itself. False takes the question away.</summary>
    public event Action<bool>? BatteryQuestion;
    public string BatteryAsk { get; private set; } = "";
    public string BatteryAction { get; private set; } = "";

    private bool _wasOnBattery;

    /// <summary>Windows tells of the power also whenever the charge moves by a percent. The question belongs only to the plug.</summary>
    internal async Task FollowGraphicsAsync(bool onBattery)
    {
        bool isUnplugged = onBattery && !_wasOnBattery;
        _wasOnBattery = onBattery;
        if (isUnplugged) await AskAboutBatteryAsync();
        if (!onBattery) await ChargerIsBackAsync();
        await FollowHertzAsync(onBattery);
    }

    internal async Task AskAboutBatteryAsync()
    {
        if (!SaveOnBattery || await _gigabytePlugin.GetGraphicsAsync() is not { } mode || mode == GraphicsMode.Saving) return;
        BatteryAsk = mode == GraphicsMode.Nvidia
            ? "Перейти в режим «Батарея»? NVIDIA вимкнеться. Екран зараз працює через неї, тому потрібен перезапуск."
            : await Task.Run(() => _card.HoldsScreen) != false
            ? "Монітор на HDMI працює через NVIDIA, тому вимкнути її зараз не можна. Від’єднайте його або перемкніть на USB-C, а тоді натисніть «Перейти»."
            : "Перейти в режим «Батарея»? NVIDIA вимкнеться одразу, без перезапуску, і ввімкнеться із зарядкою.";
        BatteryAction = mode == GraphicsMode.Nvidia ? "Перезапустити" : "Перейти";
        OnPropertyChanged(nameof(BatteryAsk));
        OnPropertyChanged(nameof(BatteryAction));
        BatteryQuestion?.Invoke(true);
    }

    internal async Task AcceptBatteryAsync()
    {
        BatteryQuestion?.Invoke(false);
        _graphicsDraft = GraphicsMode.Saving;
        await SwitchGraphicsAsync(forBattery: true);
    }

    public const int CalmHertz = 60;

    /// <summary>
    /// A calm panel in the battery mode while the charger is away: measured on an AORUS 16X, about 15 minutes of ordinary work more.
    /// Never on the NVIDIA card, where it flickers. A rate the user picks in the meantime stays.
    /// </summary>
    internal async Task FollowHertzAsync(bool onBattery)
    {
        bool isCalm = onBattery && SaveOnBattery && await _gigabytePlugin.GetGraphicsAsync() == GraphicsMode.Saving;
        bool isChanged = await Task.Run(() =>
        {
            if (isCalm && Settings.HertzBefore == null)
            {
                if (_panel.IsOnNvidia != false || _panel.Hertz is not { } now || now <= CalmHertz || !_panel.Set(CalmHertz)) return false;
                Settings.HertzBefore = now;
            }
            else if (!isCalm && Settings.HertzBefore is { } before)
            {
                if (_panel.Hertz == CalmHertz) _panel.Set(before);
                Settings.HertzBefore = null;
            }
            else return false;
            return true;
        });
        // Not in the background: the lists in the settings may change while they are written.
        if (isChanged) _settingsService.Save();
    }

    /// <summary>What went with the charger comes back with it. A battery mode chosen on the home page stays.</summary>
    internal async Task ChargerIsBackAsync()
    {
        BatteryQuestion?.Invoke(false);
        if (!Settings.IsCardOffForBattery) return;
        await _graphicsGate.WaitAsync();
        try
        {
            (Settings.IsCardOffForBattery, Settings.IsCardOffWanted) = (false, false);
            _settingsService.Save();
            if (await _gigabytePlugin.GetGraphicsAsync() != GraphicsMode.Saving) return;
            StatusToast = await CardOnAsync() ? "Зарядку підключено: NVIDIA знову працює" : "NVIDIA не вмикається. Перезапустіть комп’ютер";
        }
        finally { _graphicsGate.Release(); }
        await FollowHertzAsync(IsOnBattery);
        await PollHardwareAsync(full: true);
    }

    /// <summary>The second half of a change from NVIDIA to the battery mode, after the restart.</summary>
    internal async Task FinishBatteryModeAsync()
    {
        if (!Settings.IsCardOffWanted) return;
        Settings.IsCardOffWanted = false;
        _settingsService.Save();
        if (Settings.IsCardOffForBattery && !IsOnBattery) { Settings.IsCardOffForBattery = false; _settingsService.Save(); return; }
        if (await _gigabytePlugin.GetGraphicsAsync() != GraphicsMode.Balanced) return;
        await _graphicsGate.WaitAsync();
        try { await CardOffAsync(); }
        finally { _graphicsGate.Release(); }
        await FollowHertzAsync(IsOnBattery);
        await PollHardwareAsync(full: true);
    }

    /// <summary>A start of the laptop gives the card its power back, but its helper stays switched off until somebody turns it on.</summary>
    internal async Task RestoreCardAsync()
    {
        if (!Settings.IsCardOff || !await Task.Run(() => _card.IsPresent)) return;
        await _card.SetHelperAsync(true);
        ForgetCardOff();
        await Task.Run(() => _genericPlugin.LeaveCard(false));
    }

    private void ForgetCardOff()
    {
        Settings.IsCardOff = false;
        _settingsService.Save();
    }
}
