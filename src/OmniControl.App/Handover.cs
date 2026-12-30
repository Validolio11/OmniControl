using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using OmniControl.Core.Services;

namespace OmniControl.App;

/// <summary>
/// A click on the shortcut starts the program without rights. It wakes the copy that is already there, or lets the task of the
/// installer start one with administrator rights, which Windows does without a question. Then it goes away itself.
/// </summary>
internal static class Handover
{
    private const string Show = "Global\\OmniControl_Show", Leave = "Global\\OmniControl_Exit";

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);

    /// <summary>The running copy waits for this. Any program of the user may ask to see the window, and nothing else.</summary>
    public static EventWaitHandle ShowSignal() => Signal(Show, new SecurityIdentifier(WellKnownSidType.InteractiveSid, null));
    /// <summary>The installer asks the program to end in good order. Only administrators can.</summary>
    public static EventWaitHandle ExitSignal() => Signal(Leave, null);

    private static EventWaitHandle Signal(string name, SecurityIdentifier? others)
    {
        var rights = new EventWaitHandleSecurity();
        using var me = WindowsIdentity.GetCurrent();
        rights.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), EventWaitHandleRights.FullControl, AccessControlType.Allow));
        rights.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), EventWaitHandleRights.FullControl, AccessControlType.Allow));
        if (others != null) rights.AddAccessRule(new(others, EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, AccessControlType.Allow));
        else if (!ElevationHelper.IsAdministrator()) rights.AddAccessRule(new(me.User!, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        return EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out _, rights);
    }

    /// <summary>True when a copy was there and has been told to show its window.</summary>
    public static bool CallRunning()
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(Show, out var show)) return false;
            using (show)
            {
                AllowSetForegroundWindow(-1);
                return show.Set();
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return false; }
    }

    /// <summary>True when the task has started the program with its rights.</summary>
    public static bool StartWithRights()
    {
        if (Environment.ProcessPath is not { } exe || !AutoStart.IsProtected(exe) || !AutoStart.StartNow(exe)) return false;
        for (int i = 0; i < 100; i++)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(Show, out var show)) { show.Dispose(); return true; }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }
            Thread.Sleep(150);
        }
        return false;
    }
}
