using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace OmniControl.App;

/// <summary>Keeps window corners sharp on Windows 11, to match the cut shapes inside. Older versions ignore the request.</summary>
internal static class WindowCorners
{
    private const int CornerPreference = 33, DoNotRound = 1;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void Sharpen(Window window)
    {
        int value = DoNotRound;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, CornerPreference, ref value, sizeof(int));
    }
}
