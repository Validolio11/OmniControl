using OmniControl.Core.Models;
using OmniControl.Core.Plugins;

namespace OmniControl.Core.Services;

public sealed class PluginManager : IDisposable
{
    private readonly List<IHardwarePlugin> _plugins = new();
    private readonly SettingsService _settings;
    private readonly HashSet<IHardwarePlugin> _started = new();

    /// <summary>A sensor that hangs may hold the others only so long.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<IHardwarePlugin, Task> _late = new();

    public IReadOnlyList<IHardwarePlugin> AllPlugins => _plugins;

    public PluginManager(SettingsService settings)
    {
        _settings = settings;
    }

    public void Register(IHardwarePlugin plugin)
    {
        if (_settings.Current.EnabledPlugins.TryGetValue(plugin.Id, out var enabled))
        {
            plugin.IsEnabled = enabled;
        }
        _plugins.Add(plugin);
    }

    public async Task InitializeAllAsync(CancellationToken cancellationToken = default)
    {
        // The slowest module sets the time, not the sum of all of them.
        await Task.WhenAll(_plugins.Where(p => p.IsEnabled).Select(p => StartAsync(p, cancellationToken)));
    }

    private async Task StartAsync(IHardwarePlugin plugin, CancellationToken cancellationToken = default)
    {
        lock (_started) if (!_started.Add(plugin)) return;
        try
        {
            await plugin.InitializeAsync(cancellationToken);
        }
        catch
        {
            // Plugins report their own StatusMessage on failure
        }
    }

    public IEnumerable<T> GetActive<T>() where T : class, IHardwarePlugin
    {
        return _plugins
            .Where(p => p.IsEnabled && p.IsSupported)
            .OfType<T>();
    }

    public async Task<HardwareSnapshot> CollectHardwareSnapshotAsync(bool full = false, CancellationToken cancellationToken = default)
    {
        var snapshot = new HardwareSnapshot { IsFull = full };
        var providers = GetActive<ISensorProviderPlugin>()
            .OrderBy(p => p.Priority)
            .ToList();

        foreach (var provider in providers)
        {
            // One that has not answered yet is not asked again; its numbers stay unknown until it does.
            if (_late.TryGetValue(provider, out var late))
            {
                if (!late.IsCompleted) continue;
                _late.TryRemove(provider, out _);
            }
            try
            {
                var target = snapshot;
                var reading = Task.Run(() => provider.PopulateSnapshotAsync(target, cancellationToken), cancellationToken);
                if (await Task.WhenAny(reading, Task.Delay(Patience, cancellationToken)) == reading) await reading;
                else
                {
                    _late[provider] = reading;
                    snapshot = snapshot.Copy();
                }
            }
            catch
            {
                // Continue with remaining providers
            }
        }

        return snapshot;
    }

    public IFanAndPowerPlugin? GetPrimaryFanController()
    {
        return GetActive<IFanAndPowerPlugin>()
            .OrderByDescending(p => p.Priority)
            .FirstOrDefault();
    }

    /// <summary>A module that was off when the program started is started now.</summary>
    public async Task SetPluginEnabledAsync(string pluginId, bool enabled)
    {
        var plugin = _plugins.FirstOrDefault(p => p.Id == pluginId);
        if (plugin != null)
        {
            plugin.IsEnabled = enabled;
            _settings.Current.EnabledPlugins[pluginId] = enabled;
            _settings.Save();
            if (enabled) await StartAsync(plugin);
        }
    }

    public void Dispose()
    {
        foreach (var plugin in _plugins)
        {
            try { plugin.Dispose(); } catch { }
        }
        _plugins.Clear();
    }
}
