using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OmniControl.App.ViewModels;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private readonly Dictionary<string, int> _turns = new();

    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Shows the new value at once and writes it to the device when the slider has settled.</summary>
    protected void Set<T>(ref T field, T value, Func<bool> write, Action<bool>? done = null, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Changed(name);
        int turn = _turns[name] = _turns.GetValueOrDefault(name) + 1;
        _ = SettleAsync(name, turn, write, done);
    }

    private async Task SettleAsync(string name, int turn, Func<bool> write, Action<bool>? done)
    {
        await Task.Delay(200);
        if (_turns[name] != turn) return;
        bool ok = await Task.Run(write);
        if (_turns[name] == turn) done?.Invoke(ok);
    }
}
