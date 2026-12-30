using System.Management;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;
using OmniControl.Core.Models;
using OmniControl.Core.Plugins;
using OmniControl.Core.Services;

namespace OmniControl.Plugins.HardwareGeneric;

/// <summary>
/// Universal Windows hardware monitor & power plan plugin.
/// Works on any desktop or laptop using LibreHardwareMonitorLib + standard WMI + PowrProf.
/// </summary>
public sealed class GenericHardwarePlugin : ISensorProviderPlugin, IFanAndPowerPlugin
{
    private readonly object _open = new();
    private Computer? _computer;
    private bool _isOpen;
    private ProcessorPower? _processorPower;
    private string _cachedSystemModel = "Windows PC";
    private string _cachedCpuName = "Unknown CPU";
    private string _cachedGpuName = "Unknown GPU";
    private double _cachedTotalRamGb;

    private static readonly Guid PowerSaverScheme = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid BalancedScheme = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid HighPerformanceScheme = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    /// <summary>Chooses a power plan of Windows; 0 means done. Tests put their own here.</summary>
    internal Func<Guid, uint> ChoosePlan { get; init; } = plan => PowerSetActiveScheme(IntPtr.Zero, ref plan);

    public string Id => "hardware.generic";
    public string Name => "Universal Hardware Monitor (LHM + Windows)";
    public string Description => "Універсальний моніторинг CPU/GPU/ОЗП/накопичувачів та керування схемами живлення Windows для будь-якого ПК.";
    public string Version => "1.0.0";
    public bool RequiresElevation => false;
    public bool IsSupported => true;
    public bool IsEnabled { get; set; } = true;
    public string StatusMessage { get; private set; } = "Очікування ініціалізації";

    public int Priority => 10;
    public bool SupportsBatteryLimit => false;
    public bool SupportsFanCurve => false;
    public bool SupportsLaptopToggles => false;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await Task.Run(() =>
        {
            bool isClean = !ElevationHelper.IsAdministrator() || OldSensorDriver.Remove();
            ReadStaticSystemInfo();
            lock (_open)
            {
                _processorPower?.Dispose();
                _processorPower = new ProcessorPower();
            }

            StatusMessage = isClean ? "Працює без власного драйвера" : "Старий драйвер WinRing0 зникне після перезавантаження";
        }, cancellationToken);
    }

    /// <summary>Opened with the first look at the sensors. In the tray nobody needs them, and they take time and memory.</summary>
    private Computer? OpenSensors()
    {
        try
        {
            var computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = !_isCardLeft,
                IsMemoryEnabled = true,
                IsMotherboardEnabled = true,
                IsControllerEnabled = true,
                IsBatteryEnabled = true,
                IsStorageEnabled = false
            };
            computer.Open();
            return computer;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Базовий WMI-режим ({ex.Message})";
            return null;
        }
    }

    /// <summary>Nobody looks any more. Closed sensors hold neither memory nor the graphics card awake.</summary>
    public void Rest()
    {
        lock (_open)
        {
            try { _computer?.Close(); } catch { }
            (_computer, _isOpen) = (null, false);
        }
    }

    private readonly WorkMeter _work = new();

    /// <summary>How hard the processor and the graphics card work, without the sensors.</summary>
    public (double? Processor, double? Card) ReadWork() { lock (_work) return _work.Read(); }

    private bool _isCardLeft;

    /// <summary>While the power of the NVIDIA card changes, nothing here may hold it. Afterwards it is looked for anew.</summary>
    public void LeaveCard(bool leave)
    {
        lock (_open)
        {
            _isCardLeft = leave;
            Rest();
            (_nvidia, _isNvidiaSought) = (null, false);
        }
        lock (_work) _work.Forget();
        // The name follows the card that is there.
        if (!leave) ReadStaticSystemInfo();
    }

    private DeviceNode? _nvidia;
    private bool _isNvidiaSought;

    /// <summary>The last power state Windows knows of; asking for it does not wake the card.</summary>
    private bool IsNvidiaAsleep()
    {
        if (!_isNvidiaSought)
        {
            _nvidia = DeviceNode.Nvidia();
            _isNvidiaSought = true;
        }
        return _nvidia?.IsAsleep == true;
    }

    /// <summary>From the registry and the device tree: the same over WMI takes seconds.</summary>
    private void ReadStaticSystemInfo()
    {
        const string hardware = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\";
        string? Text(string key, string value) => (Registry.GetValue(hardware + key, value, null) as string)?.Trim() is { Length: > 0 } text ? text : null;
        if (Text("BIOS", "BaseBoardProduct") is { } board) _cachedSystemModel = $"{Text("BIOS", "BaseBoardManufacturer")} {board}".Trim();
        _cachedCpuName = Text(@"CentralProcessor\0", "ProcessorNameString") ?? _cachedCpuName;

        // Prefer discrete NVIDIA/AMD GPU over integrated graphics for display
        var gpus = DeviceNode.Present().Where(n => n.Id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) && n.Text(DeviceProperty.Class) == "Display").Select(n => n.Name ?? "").Where(n => n.Length > 0).ToList();
        _cachedGpuName = gpus.FirstOrDefault(g => g.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || g.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase))
            ?? gpus.FirstOrDefault() ?? _cachedGpuName;

        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref memory)) _cachedTotalRamGb = Math.Round(memory.Total / (1024.0 * 1024 * 1024), 1);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus { public uint Length, Load; public ulong Total, Free, TotalPage, FreePage, TotalVirtual, FreeVirtual, Extended; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte Mains, Battery, Percent, Saver; public uint Left, Full; }
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);

    public async Task PopulateSnapshotAsync(HardwareSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        await Task.Run(() =>
        {
            snapshot.SystemModel = _cachedSystemModel;
            snapshot.CpuName = _cachedCpuName;
            snapshot.GpuName = _cachedGpuName;
            snapshot.MemoryTotalGb = _cachedTotalRamGb;

            // Closed only between two readings, never in the middle of one.
            lock (_open)
            {
                if (!_isOpen) (_computer, _isOpen) = (OpenSensors(), true);
                bool sleeps = IsNvidiaAsleep();
                foreach (var hardware in _computer?.Hardware ?? Array.Empty<IHardware>())
                {
                    // A question would wake the card, and it would never sleep while the window is open.
                    if (sleeps && hardware.HardwareType == HardwareType.GpuNvidia) continue;
                    try
                    {
                        hardware.Update();
                        ProcessHardwareNode(hardware, snapshot);
                        foreach (var sub in hardware.SubHardware)
                        {
                            sub.Update();
                            ProcessHardwareNode(sub, snapshot);
                        }
                    }
                    catch { }
                }
            }

            // Fallback WMI memory & battery if LHM didn't populate them
            if (!snapshot.MemoryUsedGb.HasValue)
            {
                try
                {
                    using var osSearcher = new ManagementObjectSearcher("SELECT FreePhysicalMemory, TotalVisibleMemorySize FROM Win32_OperatingSystem");
                    using var osResults = osSearcher.Get();
                    foreach (ManagementObject obj in osResults)
                    {
                        using (obj)
                        {
                            var freeKb = Convert.ToDouble(obj["FreePhysicalMemory"] ?? 0);
                            var totalKb = Convert.ToDouble(obj["TotalVisibleMemorySize"] ?? 0);
                            snapshot.MemoryTotalGb = Math.Round(totalKb / (1024.0 * 1024.0), 1);
                            snapshot.MemoryUsedGb = Math.Round((totalKb - freeKb) / (1024.0 * 1024.0), 1);
                            break;
                        }
                    }
                }
                catch { }
            }

            if (!snapshot.BatteryPercent.HasValue)
            {
                try
                {
                    using var battSearcher = new ManagementObjectSearcher("SELECT EstimatedChargeRemaining FROM Win32_Battery");
                    using var battResults = battSearcher.Get();
                    foreach (ManagementObject obj in battResults)
                    {
                        using (obj)
                        {
                            if (obj["EstimatedChargeRemaining"] != null)
                                snapshot.BatteryPercent = Convert.ToInt32(obj["EstimatedChargeRemaining"]);
                            break;
                        }
                    }
                }
                catch { }
            }

            // The charger may be in while the battery rests at its limit; that is still power from the mains.
            if (GetSystemPowerStatus(out var power) && power.Mains <= 1) snapshot.IsCharging = power.Mains == 1;

            if (!snapshot.CpuPowerWatts.HasValue)
            {
                lock (_open) snapshot.CpuPowerWatts ??= _processorPower?.Read();
            }

            if (!snapshot.CpuLoadPercent.HasValue)
            {
                try
                {
                    using var cpuSearcher = new ManagementObjectSearcher("SELECT LoadPercentage FROM Win32_Processor");
                    using var cpuResults = cpuSearcher.Get();
                    foreach (ManagementObject obj in cpuResults)
                    {
                        using (obj)
                        {
                            if (obj["LoadPercentage"] != null)
                                snapshot.CpuLoadPercent = Convert.ToDouble(obj["LoadPercentage"]);
                            break;
                        }
                    }
                }
                catch { }
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Sensors without a driver stay at zero, and broken ones tell NaN, 255 or less than nothing. None of that is a reading,
    /// and no number is better than a wrong one.
    /// </summary>
    private static bool IsReal(ISensor sensor) => sensor.Value is float v && float.IsFinite(v) && sensor.SensorType switch
    {
        SensorType.Temperature => v is > 0 and < 130,
        SensorType.Power => v is > 0 and < 2000,
        SensorType.Load or SensorType.Level => v is >= 0 and <= 100,
        _ => v >= 0
    };

    private void ProcessHardwareNode(IHardware hardware, HardwareSnapshot snapshot)
    {
        switch (hardware.HardwareType)
        {
            case HardwareType.Cpu:
                foreach (var s in hardware.Sensors)
                {
                    if (!IsReal(s)) continue;
                    if (s.SensorType == SensorType.Temperature &&
                        (s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("Core Average", StringComparison.OrdinalIgnoreCase)))
                    {
                        snapshot.CpuTempC ??= Math.Round(s.Value!.Value, 1);
                    }
                    else if (s.SensorType == SensorType.Load && s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase))
                    {
                        snapshot.CpuLoadPercent = Math.Round(s.Value!.Value, 1);
                    }
                    else if (s.SensorType == SensorType.Power && s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                    {
                        snapshot.CpuPowerWatts = Math.Round(s.Value!.Value, 1);
                    }
                }
                break;

            case HardwareType.GpuNvidia:
            case HardwareType.GpuAmd:
            case HardwareType.GpuIntel:
                bool isDiscrete = hardware.HardwareType == HardwareType.GpuNvidia
                    || (hardware.HardwareType == HardwareType.GpuAmd && hardware.Name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase));
                foreach (var s in hardware.Sensors)
                {
                    if (!IsReal(s)) continue;
                    if (s.SensorType == SensorType.Temperature && s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                    {
                        if (isDiscrete || !snapshot.GpuTempC.HasValue)
                            snapshot.GpuTempC = Math.Round(s.Value!.Value, 1);
                    }
                    else if (s.SensorType == SensorType.Load && s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                    {
                        if (isDiscrete || !snapshot.GpuLoadPercent.HasValue)
                            snapshot.GpuLoadPercent = Math.Round(s.Value!.Value, 1);
                    }
                    else if (s.SensorType == SensorType.Power && s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                    {
                        if (isDiscrete || !snapshot.GpuPowerWatts.HasValue)
                            snapshot.GpuPowerWatts = Math.Round(s.Value!.Value, 1);
                    }
                    else if (s.SensorType == SensorType.Fan && s.Value!.Value > 0)
                    {
                        int duty = FanDutyFor(hardware.Sensors, s.Name);
                        AddOrUpdateFan(snapshot, $"lhm_{hardware.Identifier}_{s.Name}", $"{hardware.Name} {s.Name}", (int)s.Value!.Value, duty);
                    }
                }
                break;

            // The page file is reported as a second memory with the same sensor names.
            case HardwareType.Memory when hardware.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase):
                break;

            case HardwareType.Memory:
                foreach (var s in hardware.Sensors)
                {
                    if (!IsReal(s)) continue;
                    if (s.SensorType == SensorType.Data && s.Name.Equals("Memory Used", StringComparison.OrdinalIgnoreCase))
                        snapshot.MemoryUsedGb = Math.Round(s.Value!.Value, 1);
                    else if (s.SensorType == SensorType.Data && s.Name.Equals("Memory Available", StringComparison.OrdinalIgnoreCase) && snapshot.MemoryUsedGb.HasValue)
                        snapshot.MemoryTotalGb = Math.Round(snapshot.MemoryUsedGb.Value + s.Value!.Value, 1);
                }
                break;

            case HardwareType.SuperIO:
            case HardwareType.Motherboard:
            case HardwareType.Cooler:
                foreach (var s in hardware.Sensors)
                {
                    if (!IsReal(s)) continue;
                    if (s.SensorType == SensorType.Fan && s.Value!.Value > 0)
                    {
                        int duty = FanDutyFor(hardware.Sensors, s.Name);
                        AddOrUpdateFan(snapshot, $"lhm_{s.Identifier}", s.Name, (int)s.Value!.Value, duty);
                    }
                }
                break;

            case HardwareType.Battery:
                foreach (var s in hardware.Sensors)
                {
                    if (!IsReal(s)) continue;
                    if (s.SensorType == SensorType.Level && s.Name.Contains("Charge", StringComparison.OrdinalIgnoreCase))
                        snapshot.BatteryPercent ??= (int)Math.Round(s.Value!.Value);
                    else if (s.SensorType == SensorType.Level && s.Name.Contains("Degradation", StringComparison.OrdinalIgnoreCase))
                        snapshot.BatteryHealthPercent ??= Math.Clamp(100 - (int)Math.Round(s.Value!.Value), 0, 100);
                }
                break;
        }
    }

    private static int FanDutyFor(ISensor[] sensors, string fanName)
    {
        var control = sensors.FirstOrDefault(c => c.SensorType == SensorType.Control && IsReal(c) && c.Name.Equals(fanName, StringComparison.OrdinalIgnoreCase))
            ?? sensors.FirstOrDefault(c => c.SensorType == SensorType.Control && IsReal(c));
        return control?.Value is float v ? Math.Clamp((int)Math.Round(v), 0, 100) : 0;
    }

    private void AddOrUpdateFan(HardwareSnapshot snapshot, string id, string name, int rpm, int duty)
    {
        var existing = snapshot.Fans.FirstOrDefault(f => f.Id == id);
        if (existing != null)
        {
            existing.Rpm = rpm;
            existing.DutyPercent = duty;
            return;
        }

        snapshot.Fans.Add(new FanChannelInfo
        {
            Id = id,
            Name = name,
            Rpm = rpm,
            DutyPercent = duty,
            SupportsControl = false,
            SourcePlugin = Id
        });
    }

    public Task<bool> SetPerformanceProfileAsync(PerformanceProfile profile, CancellationToken cancellationToken = default)
    {
        Guid target = profile switch
        {
            PerformanceProfile.Silent => PowerSaverScheme,
            PerformanceProfile.Balanced => BalancedScheme,
            PerformanceProfile.Performance or PerformanceProfile.Turbo => HighPerformanceScheme,
            _ => BalancedScheme
        };

        var result = ChoosePlan(target);
        if (result != 0 && target != BalancedScheme)
        {
            // Modern Standby laptops often lack both High Performance and Power Saver GUIDs; fall back to Balanced
            result = ChoosePlan(BalancedScheme);
        }

        return Task.FromResult(result == 0);
    }

    public Task<bool> SetFanModeAsync(FanControlMode mode, int fixedDutyPercent = 50, CancellationToken cancellationToken = default)
        => Task.FromResult(false);

    public Task<bool> ApplyFanCurveAsync(IReadOnlyList<FanCurvePoint> points, CancellationToken cancellationToken = default)
        => Task.FromResult(false);

    public Task<bool> SetBatteryChargeLimitAsync(int maxPercent, CancellationToken cancellationToken = default)
        => Task.FromResult(false);

    public Task<bool> SetWinKeyLockAsync(bool locked, CancellationToken cancellationToken = default) => Task.FromResult(false);
    public Task<bool> SetDynamicBoostAsync(bool enabled, CancellationToken cancellationToken = default) => Task.FromResult(false);

    public void Dispose()
    {
        lock (_open)
        {
            Rest();
            _processorPower?.Dispose();
            _processorPower = null;
        }
    }
}
