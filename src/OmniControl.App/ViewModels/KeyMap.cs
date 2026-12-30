using System.Windows.Input;
using OmniControl.Core.Models;
using OmniControl.Plugins.Peripherals;

namespace OmniControl.App.ViewModels;

/// <summary>A key on the picture of the keyboard.</summary>
public sealed class KeyCap(RogKey key) : Observable
{
    private const double Unit = 60, Tall = 52, Gap = 6;

    public RogKey Key { get; } = key;
    public double X { get; } = key.X * Unit + Gap / 2;
    public double Y { get; } = key.Row * Tall;
    public double Width { get; } = key.Width * Unit - Gap;
    public double Height { get; } = Tall - Gap;
    public bool CanChange => Key.Code != 0;

    private KeyAction? _action;
    /// <summary>Null while the key does what is written on it.</summary>
    public KeyAction? Action { get => _action; set { _action = value; Changed(string.Empty); } }
    public bool IsChanged => _action != null;
    public string Label => _action?.Short ?? Key.Name;

    private bool _isPicked;
    public bool IsPicked { get => _isPicked; set { _isPicked = value; Changed(); } }
}

/// <summary>Something a key can do, as a choice in the list.</summary>
public sealed class ActionChoice(KeyAction action, bool isPicked)
{
    public KeyAction Action { get; } = action;
    public string Name => Action.Name;
    public bool IsPicked { get; } = isPicked;
}

/// <summary>
/// Other actions for the keys of a ROG Falchion RX Low Profile. They are kept in the keyboard and work without this program.
/// The keyboard confirms a change but cannot be asked about old ones, so this program remembers what it has changed itself.
/// </summary>
public sealed class KeyMap : Observable
{
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly Action<string> _tell;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int? _profile;
    private KeyCap? _picked;
    private string _group = FalchionKeys.Groups[0].Name;

    public KeyMap(AppSettings settings, Action save, Action<string> tell)
    {
        (_settings, _save, _tell) = (settings, save, tell);
        PickKey = new RelayCommand(p => Pick(p as KeyCap));
        PickGroup = new RelayCommand(p => { _group = p?.ToString() ?? _group; Changed(nameof(Group)); Changed(nameof(Choices)); });
        PickAction = new RelayCommand(p => _ = ChangeAsync((p as ActionChoice)?.Action));
        Restore = new RelayCommand(_ => _ = RestoreAsync(_picked is { IsChanged: true } key ? new[] { key } : Array.Empty<KeyCap>()));
        RestoreAll = new RelayCommand(_ => _ = RestoreAsync(Keys.Where(k => k.IsChanged).ToArray()));
    }

    public IReadOnlyList<KeyCap> Keys { get; } = FalchionKeys.Keys.Select(k => new KeyCap(k)).ToArray();
    public IReadOnlyList<KeyActionGroup> Groups => FalchionKeys.Groups;
    public string Group => _group;
    public IReadOnlyList<ActionChoice> Choices => FalchionKeys.Groups.First(g => g.Name == _group).Actions
        .Select(a => new ActionChoice(a, _picked != null && a.Code == (_picked.Action?.Code ?? _picked.Key.Code))).ToArray();

    public ICommand PickKey { get; }
    public ICommand PickGroup { get; }
    public ICommand PickAction { get; }
    public ICommand Restore { get; }
    public ICommand RestoreAll { get; }

    /// <summary>The keyboard has answered.</summary>
    public bool IsReady => _profile != null;
    public bool HasPicked => _picked != null;
    public bool CanRestore => _picked?.IsChanged == true;
    public bool CanRestoreAll => Keys.Any(k => k.IsChanged);
    public string PickedText => _picked is not { } key ? "Виберіть клавішу" : key.Action is { } action ? $"{key.Key.Name}  →  {action.Name}" : key.Key.Name;

    /// <summary>Every profile of the keyboard has keys of its own.</summary>
    private Dictionary<int, int> Remembered
        => _settings.KeyActions.TryGetValue(_profile ?? 0, out var known) ? known : _settings.KeyActions[_profile ?? 0] = new();

    public async Task RefreshAsync()
    {
        _profile = await Task.Run(AsusKeyboard.ActiveProfile);
        foreach (var key in Keys) key.Action = _profile != null && Remembered.TryGetValue(key.Key.Code, out int code) ? FalchionKeys.ActionOf(code) : null;
        Changed(string.Empty);
    }

    private void Pick(KeyCap? key)
    {
        if (key is not { CanChange: true }) return;
        if (_picked != null) _picked.IsPicked = false;
        _picked = key;
        key.IsPicked = true;
        Tell();
    }

    private void Tell()
    {
        foreach (var name in new[] { nameof(HasPicked), nameof(PickedText), nameof(CanRestore), nameof(CanRestoreAll), nameof(Choices) }) Changed(name);
    }

    private async Task ChangeAsync(KeyAction? action)
    {
        if (action == null || _picked is not { } key) return;
        if (action.Code == key.Key.Code) { await RestoreAsync(key.IsChanged ? new[] { key } : Array.Empty<KeyCap>()); return; }
        bool ok = await WriteAsync(key, action);
        _tell(ok ? $"{key.Key.Name} тепер: {action.Name}" : Silent);
    }

    private async Task RestoreAsync(IReadOnlyList<KeyCap> keys)
    {
        int done = 0;
        foreach (var key in keys)
        {
            if (!await WriteAsync(key, null)) break;
            done++;
        }
        if (keys.Count > 0) _tell(done < keys.Count ? Silent : done == 1 ? $"{keys[0].Key.Name} знову звичайна" : "Усі клавіші знову звичайні");
    }

    private const string Silent = "Клавіатура не підтвердила. Натисніть на ній клавішу й спробуйте ще раз.";

    private async Task<bool> WriteAsync(KeyCap key, KeyAction? action)
    {
        await _gate.WaitAsync();
        try
        {
            // The profile may have been changed on the keyboard since the page was opened.
            int? profile = await Task.Run(AsusKeyboard.ActiveProfile);
            if (profile != _profile) { await RefreshAsync(); return false; }
            if (_profile == null || !await Task.Run(() => AsusKeyboard.SetKey(key.Key.Code, action?.Code ?? key.Key.Code))) return false;
            key.Action = action;
            if (action == null) Remembered.Remove(key.Key.Code);
            else Remembered[key.Key.Code] = action.Code;
            _save();
            return true;
        }
        finally
        {
            _gate.Release();
            Tell();
        }
    }
}
