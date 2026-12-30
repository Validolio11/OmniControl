using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OmniControl.App.ViewModels;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private readonly Dictionary<string, int> _turns = new();

    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>
    /// Shows the new value at once and writes it to the device when the slider has settled. Only the last value of a slot is
    /// written, so a property that stands for several places in the device names the slot itself.
    /// </summary>
    protected void Set<T>(ref T field, T value, Func<bool> write, Action<bool>? done = null, string? slot = null, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Changed(name);
        slot ??= name;
        int turn = _turns[slot] = _turns.GetValueOrDefault(slot) + 1;
        _ = SettleAsync(slot, turn, write, done);
    }

    private async Task SettleAsync(string slot, int turn, Func<bool> write, Action<bool>? done)
    {
        await Task.Delay(200);
        if (_turns[slot] != turn) return;
        bool ok;
        try { ok = await Task.Run(write); }
        catch { ok = false; }
        if (_turns[slot] == turn) done?.Invoke(ok);
    }
}
