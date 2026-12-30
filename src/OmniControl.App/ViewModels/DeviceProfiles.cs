using System.Windows.Input;

namespace OmniControl.App.ViewModels;

public sealed record ProfileChoice(int Number, string Name, string Hint);

/// <summary>The profiles in the memory of a mouse or a keyboard: which one is in use, and one written into all the others.</summary>
public sealed class DeviceProfiles : Observable
{
    private readonly Func<int, bool> _pick;
    private readonly Func<bool> _copy, _restore;
    private readonly Action<string> _tell;
    private readonly Func<Task> _changed;
    private readonly string _silent;
    private int? _active;
    private bool _isSure, _hasBefore;
    private int _sureTurn;

    /// <param name="copy">Writes the active profile into the others and remembers what was there.</param>
    public DeviceProfiles(IReadOnlyList<ProfileChoice> items, string silent, string copyHint, Func<int, bool> pick, Func<bool> copy, Func<bool> restore, Action<string> tell, Func<Task> changed)
    {
        (Items, _silent, CopyHint, _pick, _copy, _restore, _tell, _changed) = (items, silent, copyHint, pick, copy, restore, tell, changed);
        Pick = new RelayCommand(p => _ = PickAsync(p as ProfileChoice));
        Copy = new RelayCommand(_ => _ = CopyAsync());
    }

    public IReadOnlyList<ProfileChoice> Items { get; }
    public string CopyHint { get; }
    public ICommand Pick { get; }
    public ICommand Copy { get; }
    public int? Active { get => _active; internal set { _active = value; Changed(); Changed(nameof(IsKnown)); } }
    public bool IsKnown => _active != null;
    public bool IsBusy { get; private set; }
    public bool IsFree => !IsBusy;
    /// <summary>Writing over the memory is asked twice, and it can be taken back until the program is closed.</summary>
    public string CopyText => IsBusy ? "Записую…" : _hasBefore ? "Повернути, як було" : _isSure ? "Перезаписати інші?" : "Записати в усі";

    private async Task PickAsync(ProfileChoice? choice)
    {
        if (choice == null || IsBusy || choice.Number == _active) { Changed(nameof(Active)); return; }
        int? before = _active;
        Active = choice.Number;
        bool ok = await WorkAsync(() => _pick(choice.Number));
        if (!ok) Active = before;
        _tell(ok ? $"Профіль: {choice.Hint}" : _silent);
        if (ok) await _changed();
    }

    private async Task CopyAsync()
    {
        if (IsBusy) return;
        if (!_hasBefore && !_isSure)
        {
            int turn = ++_sureTurn;
            _isSure = true;
            Changed(nameof(CopyText));
            await Task.Delay(5000);
            if (_isSure && !IsBusy && _sureTurn == turn) { _isSure = false; Changed(nameof(CopyText)); }
            return;
        }
        bool isBack = _hasBefore;
        _sureTurn++;
        _isSure = false;
        bool ok = await WorkAsync(isBack ? _restore : _copy);
        _hasBefore = isBack ? !ok : ok;
        Changed(nameof(CopyText));
        _tell(!ok ? _silent : isBack ? "Профілі знову такі, як були" : "Записано в усі профілі");
        await _changed();
    }

    private async Task<bool> WorkAsync(Func<bool> work)
    {
        IsBusy = true;
        Tell();
        try { return await Task.Run(work); }
        finally { IsBusy = false; Tell(); }

        void Tell() { Changed(nameof(IsBusy)); Changed(nameof(IsFree)); Changed(nameof(CopyText)); }
    }
}
