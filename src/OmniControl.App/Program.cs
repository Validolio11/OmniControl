using OmniControl.Core.Models;
using OmniControl.Core.Services;
using OmniControl.Plugins.Gigabyte;
using OmniControl.Plugins.Peripherals.Audio;

namespace OmniControl.App;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // The guard only waits for the program to end, so it never loads the interface.
        if (args is [AudioRoute.GuardArgument, var id] && int.TryParse(id, out int process))
        {
            AudioRoute.RunGuard(process);
            return;
        }
        // The installer lets the program itself do what only it knows.
        if (args is ["--register", var start] && Environment.ProcessPath is { } exe) { Environment.ExitCode = AutoStart.Register(exe, start switch { "on" => true, "off" => false, _ => null }) ? 0 : 1; return; }
        if (args is ["--unregister"]) { AutoStart.Unregister(); return; }
        if (args is ["--give-back"]) { var done = GiveBackAsync(); Environment.ExitCode = done.Wait(TimeSpan.FromSeconds(15)) && done.Result ? 0 : 1; return; }

        if (!args.Contains("--minimized") && Handover.CallRunning()) return;
        // Who says no to the question of Windows still gets everything that needs no rights.
        if (!ElevationHelper.IsAdministrator() && !args.Contains("--limited") && (Handover.StartWithRights() || ElevationHelper.RestartAsAdministrator())) return;

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    /// <summary>Before the program is removed: the laptop cools itself by its own rules again and has all of its graphics.</summary>
    private static async Task<bool> GiveBackAsync()
    {
        using var laptop = new GigabyteLaptopPlugin();
        await laptop.InitializeAsync().ConfigureAwait(false);
        // Without this program nobody would turn the NVIDIA card on again.
        if (new OmniControl.Core.Services.SettingsService().Current.IsCardOff)
        {
            var card = new OmniControl.Plugins.HardwareGeneric.NvidiaCard();
            await laptop.SetCardPowerAsync(true).ConfigureAwait(false);
            await card.FindDevicesAsync().ConfigureAwait(false);
            await card.SetHelperAsync(true).ConfigureAwait(false);
        }
        return await laptop.SetFanModeAsync(FanControlMode.Auto).ConfigureAwait(false);
    }
}
