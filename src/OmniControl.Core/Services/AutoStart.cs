using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Xml.Linq;

namespace OmniControl.Core.Services;

/// <summary>
/// Starts the program with Windows through the task scheduler, because only a task may start with administrator rights and no question.
/// The usual settings of a task are wrong for a program that stays: Windows ends it when the charger is unplugged and after three
/// days, and does not start it on battery at all. So they are written out, and an older task is put right.
/// </summary>
public static class AutoStart
{
    private const string TaskName = "OmniControlAutoStart";
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public static (bool Success, string Message) Set(bool enable)
    {
        if (Environment.ProcessPath is not { } exe) return (false, "Не вдалося визначити шлях до програми.");
        var (ok, error) = enable ? Create(exe) : Run($"/Delete /F /TN \"{TaskName}\"") is var (code, _, text) ? (code == 0, text) : default;
        return (ok, ok ? enable ? "Автозапуск увімкнено" : "Автозапуск вимкнено" : string.IsNullOrWhiteSpace(error) ? "Windows не змінила автозапуск" : error.Trim());
    }

    /// <summary>Puts a task of this program right that was made by an earlier version. Does nothing without one.</summary>
    public static bool Repair()
    {
        if (Environment.ProcessPath is not { } exe || !ElevationHelper.IsAdministrator()) return false;
        var (code, xml, _) = Run($"/Query /TN \"{TaskName}\" /XML");
        return code == 0 && NeedsRepair(xml, exe) && Create(exe).Success;
    }

    /// <summary>What the file does not say is on by default.</summary>
    public static bool NeedsRepair(string xml, string exe)
    {
        XElement task;
        try { task = XElement.Parse(xml.Trim().TrimStart('\uFEFF')); } catch (System.Xml.XmlException) { return false; }
        // A task that starts another copy belongs to that copy.
        if (task.Descendants(Ns + "Command").FirstOrDefault()?.Value.Trim().Trim('"') is not { } command || !command.Equals(exe, StringComparison.OrdinalIgnoreCase)) return false;
        string? Setting(string name) => task.Element(Ns + "Settings")?.Element(Ns + name)?.Value.Trim();
        return Setting("DisallowStartIfOnBatteries") != "false" || Setting("StopIfGoingOnBatteries") != "false" || Setting("ExecutionTimeLimit") != "PT0S";
    }

    public static string Describe(string exe, string user) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="{Ns}">
          <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(user)}</UserId></LogonTrigger></Triggers>
          <Principals><Principal id="Author"><UserId>{SecurityElement.Escape(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>5</Priority>
          </Settings>
          <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>--minimized</Arguments></Exec></Actions>
        </Task>
        """;

    private static (bool Success, string Error) Create(string exe)
    {
        string file = Path.Combine(Path.GetTempPath(), $"OmniControl-{Guid.NewGuid():N}.xml");
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            File.WriteAllText(file, Describe(exe, user.Name), System.Text.Encoding.Unicode);
            var (code, _, error) = Run($"/Create /F /TN \"{TaskName}\" /XML \"{file}\"");
            return (code == 0, error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (false, ex.Message); }
        finally { try { File.Delete(file); } catch (IOException) { } }
    }

    private static (int Code, string Text, string Error) Run(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments)
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
            if (process == null) return (-1, "", "");
            // Both at once: a full pipe would stop the other side.
            var error = process.StandardError.ReadToEndAsync();
            string text = process.StandardOutput.ReadToEnd();
            return process.WaitForExit(10000) ? (process.ExitCode, text, error.Result) : (-1, text, "");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return (-1, "", ex.Message); }
    }
}
