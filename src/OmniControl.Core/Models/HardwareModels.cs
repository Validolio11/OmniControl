namespace OmniControl.Core.Models;

public enum FanControlMode
{
    Auto,
    Silent,
    Balanced,
    Turbo,
    Fixed,
    CustomCurve
}

/// <summary>The panel on the NVIDIA card; the panel on the built-in one with NVIDIA as a helper; NVIDIA without power.</summary>
public enum GraphicsMode { Nvidia, Balanced, Saving }

public enum PerformanceProfile
{
    Silent,
    Balanced,
    Performance,
    Turbo
}

public sealed class FanCurvePoint
{
    public int TemperatureC { get; set; }
    public int DutyPercent { get; set; }

    public FanCurvePoint() { }

    public FanCurvePoint(int temperatureC, int dutyPercent)
    {
        TemperatureC = temperatureC;
        DutyPercent = dutyPercent;
    }
}

public sealed class FanChannelInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Rpm { get; set; }
    public int DutyPercent { get; set; }
    public bool SupportsControl { get; set; }
    public string SourcePlugin { get; set; } = string.Empty;
}

public sealed class SensorReading
{
    public string Id { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public double Value { get; set; }
    public string Unit { get; set; } = string.Empty;
}

public sealed class HardwareSnapshot
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    /// <summary>Asks for switches and battery settings as well, not only the fast readings.</summary>
    public bool IsFull { get; init; }
    public string SystemModel { get; set; } = "Windows PC";
    public string CpuName { get; set; } = "Unknown CPU";
    public string GpuName { get; set; } = "Unknown GPU";

    public double? CpuTempC { get; set; }
    public double? CpuLoadPercent { get; set; }
    public double? CpuPowerWatts { get; set; }

    public double? GpuTempC { get; set; }
    public double? GpuLoadPercent { get; set; }
    public double? GpuPowerWatts { get; set; }

    public double? MemoryUsedGb { get; set; }
    public double? MemoryTotalGb { get; set; }

    public int? BatteryPercent { get; set; }
    public int? BatteryHealthPercent { get; set; }
    public double? BatteryTempC { get; set; }
    public bool? IsCharging { get; set; }
    public int? BatteryChargeLimitPercent { get; set; }

    public bool? WinKeyLocked { get; set; }
    public bool? DynamicBoostEnabled { get; set; }
    public bool? AiBoostEnabled { get; set; }
    public GraphicsMode? Graphics { get; set; }

    public FanControlMode CurrentFanMode { get; set; } = FanControlMode.Auto;
    public PerformanceProfile CurrentProfile { get; set; } = PerformanceProfile.Balanced;

    public List<FanChannelInfo> Fans { get; set; } = new();
    public List<SensorReading> ExtraSensors { get; set; } = new();

    /// <summary>The same readings on their own: whoever still writes to the old one changes nothing here.</summary>
    public HardwareSnapshot Copy()
    {
        var copy = (HardwareSnapshot)MemberwiseClone();
        (copy.Fans, copy.ExtraSensors) = (new(Fans), new(ExtraSensors));
        return copy;
    }
}
