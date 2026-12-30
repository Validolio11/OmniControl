using System.ComponentModel;
using System.Diagnostics;
using System.ServiceProcess;
using Microsoft.Win32;

namespace OmniControl.Plugins.HardwareGeneric;

/// <summary>
/// Versions before 1.3 put the WinRing0 driver next to the program and loaded it. Any program could use it
/// to take over Windows (CVE-2020-14979), so what is left of it is removed. Drivers of other programs are not touched.
/// </summary>
public static class OldSensorDriver
{
    private const string Service = "R0OmniControl", FileName = "OmniControl.sys";

    /// <summary>Needs administrator rights. Returns true when nothing is left.</summary>
    public static bool Remove()
    {
        string? path = ImagePath();
        bool isFileGone = true;
        if (path != null)
        {
            // The name alone is not proof: the service must run our own file.
            if (!Path.GetFileName(path).Equals(FileName, StringComparison.OrdinalIgnoreCase)) return true;
            try
            {
                using var service = new ServiceController(Service);
                if (service.Status == ServiceControllerStatus.Running)
                {
                    service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(5));
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or System.ServiceProcess.TimeoutException) { }
            // Also when it did not stop in time: Windows then removes the service at the next restart.
            try
            {
                using var delete = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), $"delete {Service}") { CreateNoWindow = true, UseShellExecute = false });
                delete?.WaitForExit(5000);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            isFileGone = RemoveFile(Path.GetDirectoryName(path)!);
        }
        return isFileGone & RemoveFile(AppContext.BaseDirectory) && ImagePath() == null;
    }

    private static string? ImagePath()
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{Service}");
        return (key?.GetValue("ImagePath") as string)?.Replace(@"\??\", "", StringComparison.Ordinal);
    }

    public static bool RemoveFile(string folder)
    {
        string file = Path.Combine(folder, FileName);
        try
        {
            if (!File.Exists(file) || !IsWinRing(file)) return true;
            File.Delete(file);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool IsWinRing(string file)
        => FileVersionInfo.GetVersionInfo(file).OriginalFilename?.StartsWith("WinRing0", StringComparison.OrdinalIgnoreCase) == true;
}
