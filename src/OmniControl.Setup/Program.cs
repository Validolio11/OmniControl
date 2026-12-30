using System;
using System.Linq;
using System.Threading;

namespace OmniControl.Setup
{
    /// <summary>/update and /quiet work without a window; /show opens the program afterwards.</summary>
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            bool Has(string name) => args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            using (var only = new Mutex(true, @"Global\OmniControl_Setup", out bool isFirst))
            {
                if (!isFirst) return 3;
                bool removes = Has("/uninstall") || !Installer.HasPayload;
                var silent = new Installer((_, __) => { });
                if (!Has("/update") && !Has("/quiet"))
                {
                    new System.Windows.Application().Run(new Window(removes, silent.IsInstalled));
                    return 0;
                }
                try
                {
                    if (removes) silent.Uninstall(withSettings: false);
                    else silent.Install(silent.IsInstalled ? "keep" : "on", Has("/show"));
                    return 0;
                }
                catch (Exception ex) { silent.Log("failed: " + ex); return 1; }
            }
        }
    }
}
