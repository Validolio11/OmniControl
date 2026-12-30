namespace OmniControl.Plugins.Gigabyte;

/// <summary>The questions and commands of the laptop's BIOS. Apart from WMI so that tests need no hardware.</summary>
public interface ILaptopBus : IDisposable
{
    BiosGuard Guard { get; }
    bool IsHardwarePresent { get; }
    bool IsConnected { get; }
    string LastError { get; }
    bool ProbeAndConnect();
    Task<int?> GetScalarAsync(string methodName, CancellationToken ct = default);
    Task<(byte Temperature, byte Speed)?> GetFanStepAsync(byte index, CancellationToken ct = default);
    Task<(bool Ok, byte R, byte G, byte B, byte Level, byte Status)> GetLightBarAsync(byte index = 0, CancellationToken ct = default);
    Task<bool> InvokeSetByteAsync(string methodName, byte value, CancellationToken ct = default);
    Task<bool> InvokeSetNamedAsync(string methodName, Dictionary<string, object> args, CancellationToken ct = default);
}
