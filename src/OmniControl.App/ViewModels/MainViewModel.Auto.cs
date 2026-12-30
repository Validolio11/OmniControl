using System.Windows.Threading;
using OmniControl.Core.Models;
using OmniControl.Core.Services;

namespace OmniControl.App.ViewModels;

// The profile that follows what the laptop does.
public sealed partial class MainViewModel
{
    /// <summary>The choice that is not one of the profiles.</summary>
    public const string Auto = "Auto";
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(4);

    private readonly AutoPilot _pilot = new();
    private DispatcherTimer? _lookTimer;
    private bool _isLooking;
    private long _lookedAt;

    private bool _isAuto;
    /// <summary>The program chooses the profile. Any choice of the user ends it.</summary>
    public bool IsAuto
    {
        get => _isAuto;
        private set
        {
            if (_isAuto == value) return;
            _isAuto = value;
            _pilot.Forget();
            OnPropertyChanged();
            OnPropertyChanged(nameof(FanView));
            OnPropertyChanged(nameof(ProfileView));
            OnPropertyChanged(nameof(AutoText));
            if (_isReady) WatchSituation();
        }
    }

    /// <summary>What is chosen: a profile or the automatic one.</summary>
    public string ProfileView => IsAuto ? Auto : ActiveProfile.ToString();

    /// <summary>What the automatic choice has on now, and why.</summary>
    public string? AutoText => !IsAuto ? null : $"Зараз «{ProfileName}»" + (IsSaving ? ": без зарядки" : _pilot.Reason switch
    {
        AutoReason.Calm => ": роботи мало",
        AutoReason.Card => ": працює відеокарта",
        AutoReason.Heat => ": ноутбук довго гарячий",
        AutoReason.Struggle => ": «Ігровий» не встигав охолоджувати",
        AutoReason.Waiting => ", скоро буде тихіше",
        _ => ": звичайна робота"
    });

    /// <summary>It begins with the balance and sees the rest by itself. Without the charger it waits with the quiet profile.</summary>
    public Task SetAutoAsync() => IsAuto && Settings.IsProfileAuto ? Task.CompletedTask : ChangeProfileAsync(IsSaving ? PerformanceProfile.Silent : PerformanceProfile.Balanced, isAuto: true);

    /// <summary>Goes on in the tray as well, that is where the program is while somebody plays.</summary>
    private void WatchSituation()
    {
        _lookTimer?.Stop();
        _lookTimer = null;
        if (!IsAuto || _isDisposed) return;
        _lookTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Look };
        _lookTimer.Tick += (_, _) => _ = LookAsync();
        _lookTimer.Start();
    }

    private async Task LookAsync()
    {
        // On the battery the quiet profile stays, so there is nothing to look for.
        if (_isLooking || _isDisposed || IsSaving) return;
        _isLooking = true;
        try
        {
            var seen = await Task.Run(async () =>
            {
                var (processor, card) = _genericPlugin.ReadWork();
                var (processorHeat, cardHeat) = await _gigabytePlugin.ReadHeatAsync();
                // The controller repeats the last temperature of a card that sleeps.
                return new Situation(processor, card, card > 5 && cardHeat > (processorHeat ?? 0) ? cardHeat : processorHeat);
            });
            long now = Environment.TickCount64;
            var passed = TimeSpan.FromMilliseconds(now - _lookedAt);
            _lookedAt = now;
            // The laptop slept, or this is the first look.
            if (passed > Look * 5) { _pilot.Forget(); passed = Look; }
            await FollowSituationAsync(seen, passed);
        }
        finally { _isLooking = false; }
    }

    internal async Task FollowSituationAsync(Situation seen, TimeSpan passed)
    {
        if (!IsAuto || IsSaving) return;
        var to = _pilot.Follow(ActiveProfile, seen, passed);
        if (to != ActiveProfile)
        {
            int turn = _profileTurn;
            await _powerGate.WaitAsync();
            try
            {
                if (turn != _profileTurn || !IsAuto || IsSaving || _isDisposed) return;
                bool ok = await ApplyProfileAsync(to);
                // A click that came in the meantime has the last word.
                if (turn != _profileTurn) return;
                if (ok) Settings.LastProfile = ActiveProfile = to;
                else _pilot.Rest();
            }
            finally { _powerGate.Release(); }
        }
        OnPropertyChanged(nameof(AutoText));
    }
}
