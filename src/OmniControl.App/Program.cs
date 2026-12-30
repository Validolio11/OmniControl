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
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
