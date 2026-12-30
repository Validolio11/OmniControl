using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>Changes the default audio device, which Windows has no public interface for.</summary>
public static class DefaultOutput
{
    private static readonly Role[] Roles = { Role.Console, Role.Multimedia, Role.Communications };

    public static bool Set(string deviceId)
    {
        try
        {
            var policy = (IPolicyConfigVista)new PolicyConfigVistaClient();
            foreach (var role in Roles) policy.SetDefaultEndpoint(deviceId, role);
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or FileNotFoundException)
        {
            return false;
        }
    }

    /// <summary>The same as "disable" and "enable" in the sound settings of Windows.</summary>
    public static bool SetVisible(string deviceId, bool isVisible)
    {
        try
        {
            return ((IPolicyConfig)new PolicyConfigClient()).SetEndpointVisibility(deviceId, isVisible ? 1 : 0) == 0;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or FileNotFoundException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static string? Get(MMDeviceEnumerator devices, DataFlow flow)
    {
        if (!devices.HasDefaultAudioEndpoint(flow, Role.Multimedia)) return null;
        using var device = devices.GetDefaultAudioEndpoint(flow, Role.Multimedia);
        return device.ID;
    }

    [ComImport, Guid("294935CE-F637-4E7C-A41B-AB255460B862")]
    private class PolicyConfigVistaClient { }

    [Guid("568b9108-44bf-40b4-9006-86afe5b5a620"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfigVista
    {
        int GetMixFormat(string pszDeviceName, IntPtr ppFormat);
        int GetDeviceFormat(string pszDeviceName, int bDefault, IntPtr ppFormat);
        int SetDeviceFormat(string pszDeviceName, IntPtr pEndpointFormat, IntPtr MixFormat);
        int GetProcessingPeriod(string pszDeviceName, int bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
        int SetProcessingPeriod(string pszDeviceName, IntPtr pmftPeriod);
        int GetShareMode(string pszDeviceName, IntPtr pMode);
        int SetShareMode(string pszDeviceName, IntPtr mode);
        int GetPropertyValue(string pszDeviceName, IntPtr key, IntPtr pv);
        int SetPropertyValue(string pszDeviceName, IntPtr key, IntPtr pv);
        int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, Role eRole);
        int SetEndpointVisibility(string pszDeviceName, int bVisible);
    }

    // The older interface above accepts a new visibility and does nothing with it on Windows 11.
    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfigClient { }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(IntPtr id, IntPtr format);
        [PreserveSig] int GetDeviceFormat(IntPtr id, int isDefault, IntPtr format);
        [PreserveSig] int ResetDeviceFormat(IntPtr id);
        [PreserveSig] int SetDeviceFormat(IntPtr id, IntPtr endpoint, IntPtr mix);
        [PreserveSig] int GetProcessingPeriod(IntPtr id, int isDefault, IntPtr usual, IntPtr least);
        [PreserveSig] int SetProcessingPeriod(IntPtr id, IntPtr period);
        [PreserveSig] int GetShareMode(IntPtr id, IntPtr mode);
        [PreserveSig] int SetShareMode(IntPtr id, IntPtr mode);
        [PreserveSig] int GetPropertyValue(IntPtr id, int store, IntPtr key, IntPtr value);
        [PreserveSig] int SetPropertyValue(IntPtr id, int store, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, Role role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int isVisible);
    }
}
