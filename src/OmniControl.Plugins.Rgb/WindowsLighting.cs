using Microsoft.Win32;

namespace OmniControl.Plugins.Rgb;

/// <summary>Dynamic Lighting in the personalization settings of Windows. While it is on, Windows may repaint mice and keyboards.</summary>
public static class WindowsLighting
{
    private const string Key = @"HKEY_CURRENT_USER\Software\Microsoft\Lighting", Name = "AmbientLightingEnabled";

    public static bool IsOn
    {
        get => Registry.GetValue(Key, Name, 0) is 1;
        set => Registry.SetValue(Key, Name, value ? 1 : 0, RegistryValueKind.DWord);
    }
}
