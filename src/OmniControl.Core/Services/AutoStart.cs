using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Xml.Linq;

namespace OmniControl.Core.Services;

/// <summary>
/// Starts the program with Windows through the task scheduler, because only a task may start with administrator rights and no question.
/// The usual settings of a task are wrong for a program that stays: Windows ends it when the charger is unplugged and after three
/// days, and does not start it on battery at all. So they are written out, and an older task is put right.
/// A file that starts with such rights must not lie where any program may replace it, so it is copied to Program Files first.
/// </summary>
public static class AutoStart
{
    private const string TaskName = "OmniControlAutoStart";
    /// <summary>Has no trigger. The shortcut runs it, so the program gets its rights without a question.</summary>
    private const string StartName = "OmniControl";
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public static (bool Success, string Message) Set(bool enable)
    {
        if (Environment.ProcessPath is not { } exe) return (false, "Не вдалося визначити шлях до програми.");
        var (ok, error) = enable ? Create(exe) : Run($"/Delete /F /TN \"{TaskName}\"") is var (code, _, text) ? (code == 0, text) : default;
        return (ok, ok ? enable ? "Автозапуск увімкнено" : "Автозапуск вимкнено" : string.IsNullOrWhiteSpace(error) ? "Windows не змінила автозапуск" : error.Trim());
    }

    /// <summary>For the installer: the task of the shortcut, and the one that starts with Windows. Null leaves that as it is.</summary>
    public static bool Register(string exe, bool? withWindows)
    {
        bool had = IsOn();
        bool ok = Create(exe, StartName, "--show", isAtLogon: false).Success;
        if (withWindows ?? had) return Create(exe).Success && ok;
        if (had) Run($"/Delete /F /TN \"{TaskName}\"");
        return ok;
    }

    /// <summary>Whether Windows starts the program. The installer and the user can change that without the page of settings.</summary>
    public static bool IsOn() => Run($"/Query /TN \"{TaskName}\"").Code == 0;

    public static void Unregister()
    {
        foreach (var name in new[] { TaskName, StartName }) Run($"/Delete /F /TN \"{name}\"");
    }

    /// <summary>Starts this very file with administrator rights through its task. False when there is no such task.</summary>
    public static bool StartNow(string exe)
        => Run($"/Query /TN \"{StartName}\" /XML") is { Code: 0 } task && IsOurs(task.Text, exe) && Run($"/Run /TN \"{StartName}\"").Code == 0;

    /// <summary>Puts a task of this program right that was made by an earlier version. Does nothing without one.</summary>
    public static bool Repair()
    {
        if (Environment.ProcessPath is not { } exe || !ElevationHelper.IsAdministrator()) return false;
        var (code, xml, _) = Run($"/Query /TN \"{TaskName}\" /XML");
        if (code != 0) return false;
        if (IsOurs(xml, exe)) return (NeedsRepair(xml, exe) || !IsProtected(exe) && IsWhole(exe)) && Create(exe).Success;
        // The task starts the copy in Program Files, and a newer version has just been opened from elsewhere.
        return !IsProtected(exe) && IsWhole(exe) && IsOurs(xml, HomeOf(exe, Home)) && IsNewer(exe, HomeOf(exe, Home)) && Settle(exe, Home) != null;
    }

    /// <summary>What the file does not say is on by default.</summary>
    public static bool NeedsRepair(string xml, string exe)
    {
        XElement task;
        try { task = XElement.Parse(xml.Trim().TrimStart('\uFEFF')); } catch (System.Xml.XmlException) { return false; }
        // A task that starts another copy belongs to that copy.
        if (!IsOurs(xml, exe)) return false;
        string? Setting(string name) => task.Element(Ns + "Settings")?.Element(Ns + name)?.Value.Trim();
        return Setting("DisallowStartIfOnBatteries") != "false" || Setting("StopIfGoingOnBatteries") != "false" || Setting("ExecutionTimeLimit") != "PT0S";
    }

    private static bool IsOurs(string xml, string exe)
    {
        try { return XElement.Parse(xml.Trim().TrimStart('\uFEFF')).Descendants(Ns + "Command").FirstOrDefault()?.Value.Trim().Trim('"').Equals(exe, StringComparison.OrdinalIgnoreCase) == true; }
        catch (System.Xml.XmlException) { return false; }
    }

    // ===== Where the file may lie =====

    private static string Home => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OmniControl");
    private static string HomeOf(string exe, string home) => Path.Combine(home, Path.GetFileName(exe));

    /// <summary>Only administrators can write there.</summary>
    public static bool IsProtected(string exe)
        => new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Windows }
            .Select(Environment.GetFolderPath).Any(root => root.Length > 0 && Path.GetFullPath(exe).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    /// <summary>One file that works alone. A build with its libraries beside it is left where it is.</summary>
    internal static bool IsWhole(string exe) => !File.Exists(Path.ChangeExtension(exe, ".dll"));

    private static bool IsNewer(string exe, string than)
    {
        static Version Of(string file) => FileVersionInfo.GetVersionInfo(file) is var v ? new(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart) : new();
        try { return !File.Exists(than) || Of(exe) > Of(than); } catch (IOException) { return false; }
    }

    /// <summary>Copies the program there and returns its new place; null when that is not possible.</summary>
    internal static string? Settle(string exe, string home)
    {
        string target = HomeOf(exe, home), draft = target + ".new";
        try
        {
            Directory.CreateDirectory(home);
            File.Copy(exe, draft, overwrite: true);
            File.Move(draft, target, overwrite: true);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(draft); } catch (Exception late) when (late is IOException or UnauthorizedAccessException) { }
            return null;
        }
    }

    public static string Describe(string exe, string user, string arguments = "--minimized", bool isAtLogon = true) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="{Ns}">
          <Triggers>{(isAtLogon ? $"<LogonTrigger><Enabled>true</Enabled><UserId>{SecurityElement.Escape(user)}</UserId></LogonTrigger>" : "")}</Triggers>
          <Principals><Principal id="Author"><UserId>{SecurityElement.Escape(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>5</Priority>
          </Settings>
          <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>{arguments}</Arguments></Exec></Actions>
        </Task>
        """;

    private static (bool Success, string Error) Create(string exe, string name = TaskName, string arguments = "--minimized", bool isAtLogon = true)
    {
        if (!IsProtected(exe) && IsWhole(exe))
        {
            if (Settle(exe, Home) is not { } safe) return (false, "Не вдалося скопіювати програму в Program Files.");
            exe = safe;
        }
        string file = Path.Combine(Path.GetTempPath(), $"OmniControl-{Guid.NewGuid():N}.xml");
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            File.WriteAllText(file, Describe(exe, user.Name, arguments, isAtLogon), System.Text.Encoding.Unicode);
            var (code, _, error) = Run($"/Create /F /TN \"{name}\" /XML \"{file}\"");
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
            // Both at once: a full pipe would stop the other side, and waiting first keeps a hung process from blocking forever.
            var text = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10000))
            {
                try { process.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                return (-1, "", "schtasks timed out");
            }
            return (process.ExitCode, text.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return (-1, "", ex.Message); }
    }
}
