using OmniControl.Core.Models;
using OmniControl.Core.Services;
using OmniControl.Plugins.Drivers;
using OmniControl.Plugins.Gigabyte;
using OmniControl.Plugins.HardwareGeneric;
using OmniControl.Plugins.Peripherals;
using OmniControl.Plugins.Rgb;
using Xunit;

namespace OmniControl.Tests;

public class OmniControlCoreAndPluginTests
{
    [Fact]
    public void RgbColor_HexRoundTrip_Works()
    {
        var color = RgbColor.FromHex("#00D4FF");
        Assert.Equal(0, color.R);
        Assert.Equal(212, color.G);
        Assert.Equal(255, color.B);
        Assert.Equal("#00D4FF", color.Hex);
    }

    [Fact]
    public void SettingsService_LoadsDefaultsCleanly()
    {
        var svc = new SettingsService();
        var s = svc.Load();
        Assert.True(s.PollingIntervalMs >= 1000);
        Assert.Equal(5, s.CustomFanCurve.Count);
    }

    [Fact, Trait("Category", "LocalHardware")] // reads the real computer, so it is left out of the isolated run
    public async Task PluginManager_InitializesAndDetectsLocalHardware()
    {
        var settings = new SettingsService();
        settings.Load();
        using var pm = new PluginManager(settings);

        var gb = new GigabyteLaptopPlugin();
        var gen = new GenericHardwarePlugin();
        var periph = new UniversalPeripheralsPlugin();
        var audio = new AudioAndEqPlugin();
        var hidRgb = new HidPeripheralRgbPlugin();
        var drivers = new WindowsDriverUpdatePlugin();

        pm.Register(gb);
        pm.Register(gen);
        pm.Register(periph);
        pm.Register(audio);
        pm.Register(hidRgb);
        pm.Register(drivers);

        await pm.InitializeAllAsync();

        var snap = await pm.CollectHardwareSnapshotAsync();
        Assert.False(string.IsNullOrWhiteSpace(snap.CpuName));
        Assert.False(string.IsNullOrWhiteSpace(snap.SystemModel));

        var devices = await periph.ScanPeripheralsAsync();
        Assert.NotEmpty(devices);

        var endpoints = await audio.GetAudioEndpointsAsync();
        Assert.NotEmpty(endpoints);

        var installedDrivers = await drivers.ScanInstalledDriversAsync();
        Assert.NotEmpty(installedDrivers);

        var bloat = await drivers.ScanVendorBloatwareAsync();
        Assert.Equal(3, bloat.Count);
    }

    [Fact, Trait("Category", "LocalHardware")] // reads the real computer, so it is left out of the isolated run
    public async Task Sensors_WorkWithoutADriver()
    {
        using var sensors = new GenericHardwarePlugin();
        await sensors.InitializeAsync();
        await Task.Delay(1100);
        var snapshot = new HardwareSnapshot();
        await sensors.PopulateSnapshotAsync(snapshot);
        Assert.InRange(snapshot.CpuPowerWatts ?? 0, 0.5, 400);
        Assert.InRange(snapshot.CpuLoadPercent ?? -1, 0, 100);
        // The page file must not be counted as memory.
        double installed = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / Math.Pow(1024, 3);
        Assert.InRange(snapshot.MemoryTotalGb ?? 0, installed * 0.95, installed * 1.05);
        Assert.InRange(snapshot.MemoryUsedGb ?? 0, 1, installed);
    }

    [Fact]
    public void SensorLibrary_CarriesNoWinRing()
    {
        string library = typeof(LibreHardwareMonitor.Hardware.Computer).Assembly.Location;
        Assert.DoesNotContain("WinRing0", System.Text.Encoding.Latin1.GetString(System.IO.File.ReadAllBytes(library)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OldDriver_FileIsRemovedOnlyWhenItIsWinRing()
    {
        string folder = System.IO.Directory.CreateTempSubdirectory().FullName, file = System.IO.Path.Combine(folder, "OmniControl.sys");
        System.IO.File.WriteAllText(file, "something else");
        Assert.True(OldSensorDriver.RemoveFile(folder));
        Assert.True(System.IO.File.Exists(file));
        System.IO.Directory.Delete(folder, true);
    }

    [Fact]
    public void HidLampArray_ReportBuilders_FormatCorrectly()
    {
        var ctrl = HidPeripheralRgbPlugin.BuildLampArrayControlReport(0x06, 51, autonomousMode: false);
        Assert.Equal(51, ctrl.Length);
        Assert.Equal(0x06, ctrl[0]);
        Assert.Equal(0x00, ctrl[1]);

        var range = HidPeripheralRgbPlugin.BuildLampRangeUpdateReport(0x05, 51, 0, 81, 0xF9, 0xE2, 0x4A, 0xFF);
        Assert.Equal(51, range.Length);
        Assert.Equal(0x05, range[0]);
        Assert.Equal(0x01, range[1]); // UpdateComplete
        Assert.Equal(0x00, range[2]);
        Assert.Equal(0x00, range[3]);
        Assert.Equal(81, range[4]);
        Assert.Equal(0x00, range[5]);
        Assert.Equal(0xF9, range[6]);
        Assert.Equal(0xE2, range[7]);
        Assert.Equal(0x4A, range[8]);
        Assert.Equal(0xFF, range[9]);
    }
}
