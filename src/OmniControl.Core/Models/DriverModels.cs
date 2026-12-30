namespace OmniControl.Core.Models;

public sealed class DriverItemInfo
{
    public string DeviceName { get; set; } = string.Empty;
    public string DeviceClass { get; set; } = string.Empty;
    public string Manufacturer { get; set; } = string.Empty;
    public string DriverVersion { get; set; } = string.Empty;
    public DateTime? DriverDate { get; set; }
    public string DriverDateDisplay => DriverDate?.ToString("yyyy-MM-dd") ?? "Невідомо";
    public string HardwareId { get; set; } = string.Empty;
    public bool HasProblem { get; set; }
    /// <summary>Built-in Windows drivers carry old dates on purpose and update with the system.</summary>
    private bool IsPartOfWindows => DriverVersion.StartsWith("10.0.", StringComparison.Ordinal) &&
        Manufacturer.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
    /// <summary>Intel dates its chipset files 1968, so that any other driver wins over them. No real driver is that old.</summary>
    private static bool IsReal(DateTime date) => date.Year >= 1990;
    public bool IsOutdatedHint => !IsPartOfWindows && DriverDate is { } date && IsReal(date) && date < DateTime.Now.AddYears(-2);
    public string StatusText => HasProblem ? "Помилка пристрою" : (IsOutdatedHint ? "Варто перевірити" : "Актуальний");
}

public sealed class AvailableUpdateInfo
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty; // Windows Update / Winget / Vendor
    public string Version { get; set; } = string.Empty;
    public string SizeText { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool CanAutoInstall { get; set; }
    public string? ExternalUrl { get; set; }
    public string? DownloadUrl { get; set; }
}

public sealed class VendorBloatwareStatus
{
    public string VendorName { get; set; } = string.Empty;
    public string AppName { get; set; } = string.Empty;
    public int RunningProcessCount { get; set; }
    public double MemoryUsageMb { get; set; }
    public int RunningServiceCount { get; set; }
    public string Recommendation { get; set; } = string.Empty;
    public bool IsDetected => RunningProcessCount > 0 || RunningServiceCount > 0;
}

/// <summary>Percent is null when the length of the step is not known.</summary>
public readonly record struct DriverProgress(string Step, int? Percent = null);
