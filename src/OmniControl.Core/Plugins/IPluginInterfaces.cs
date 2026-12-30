using OmniControl.Core.Models;

namespace OmniControl.Core.Plugins;

public interface IHardwarePlugin : IDisposable
{
    string Id { get; }
    string Name { get; }
    string Description { get; }
    string Version { get; }
    bool RequiresElevation { get; }
    bool IsSupported { get; }
    bool IsEnabled { get; set; }
    string StatusMessage { get; }

    Task InitializeAsync(CancellationToken cancellationToken = default);
}

public interface ISensorProviderPlugin : IHardwarePlugin
{
    int Priority { get; }
    Task PopulateSnapshotAsync(HardwareSnapshot snapshot, CancellationToken cancellationToken = default);
}

public interface IFanAndPowerPlugin : IHardwarePlugin
{
    int Priority { get; }
    bool SupportsBatteryLimit { get; }
    bool SupportsFanCurve { get; }
    bool SupportsLaptopToggles { get; }

    Task<bool> SetPerformanceProfileAsync(PerformanceProfile profile, CancellationToken cancellationToken = default);
    Task<bool> SetFanModeAsync(FanControlMode mode, int fixedDutyPercent = 50, CancellationToken cancellationToken = default);
    Task<bool> ApplyFanCurveAsync(IReadOnlyList<FanCurvePoint> points, CancellationToken cancellationToken = default);
    Task<bool> SetBatteryChargeLimitAsync(int maxPercent, CancellationToken cancellationToken = default);
    Task<bool> SetWinKeyLockAsync(bool locked, CancellationToken cancellationToken = default);
    Task<bool> SetDynamicBoostAsync(bool enabled, CancellationToken cancellationToken = default);
}

public interface ILightingPlugin : IHardwarePlugin
{
    Task<IReadOnlyList<RgbZoneInfo>> GetZonesAsync(CancellationToken cancellationToken = default);
    Task<bool> ApplyZoneAsync(string zoneId, RgbColor color, int brightnessPercent, RgbEffectMode mode, CancellationToken cancellationToken = default);
    Task<bool> ApplyZoneAsync(string zoneId, LightState state, CancellationToken cancellationToken = default)
        => ApplyZoneAsync(zoneId, RgbColor.FromHex(state.Hex), state.Brightness, state.Effect, cancellationToken);
}

public interface IPeripheralPlugin : IHardwarePlugin
{
    Task<IReadOnlyList<PeripheralDeviceInfo>> ScanPeripheralsAsync(CancellationToken cancellationToken = default);
    Task<string> RunDiagnosticsAsync(string deviceId, CancellationToken cancellationToken = default);
}

public interface IAudioPlugin : IHardwarePlugin
{
    Task<IReadOnlyList<AudioEndpointInfo>> GetAudioEndpointsAsync(CancellationToken cancellationToken = default);
    Task<bool> SetVolumeAsync(string endpointId, int volumePercent, CancellationToken cancellationToken = default);
    Task<bool> SetMuteAsync(string endpointId, bool muted, CancellationToken cancellationToken = default);
    Task<bool> SetDefaultEndpointAsync(string endpointId, CancellationToken cancellationToken = default);
    IReadOnlyList<AudioEqPreset> GetEqPresets();
}

public interface IDriverUpdatePlugin : IHardwarePlugin
{
    Task<IReadOnlyList<DriverItemInfo>> ScanInstalledDriversAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AvailableUpdateInfo>> CheckWindowsUpdatesAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AvailableUpdateInfo>> CheckGraphicsDriverAsync(CancellationToken cancellationToken = default);
    Task<(bool Success, string Message)> InstallUpdateAsync(AvailableUpdateInfo update, IProgress<DriverProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AvailableUpdateInfo>> CheckWingetUpgradesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AvailableUpdateInfo>> GetVendorManualLinksAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<VendorBloatwareStatus>> ScanVendorBloatwareAsync(CancellationToken cancellationToken = default);
}
