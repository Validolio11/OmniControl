using System.Text.Json;
using OmniControl.Core.Models;

namespace OmniControl.Core.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string SettingsDirectory { get; }
    public string SettingsFilePath { get; }
    public AppSettings Current { get; private set; } = new();

    /// <summary>Tests keep their settings elsewhere, never in the file of the user.</summary>
    internal static string? OtherFolder { get; set; }

    public SettingsService()
    {
        SettingsDirectory = OtherFolder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "OmniControl");
        SettingsFilePath = Path.Combine(SettingsDirectory, "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    Current = loaded;
                    return Current;
                }
            }
        }
        catch
        {
            // The defaults will be saved over it, so the unreadable file is kept aside.
            try { File.Copy(SettingsFilePath, SettingsFilePath + ".broken", overwrite: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        Current = new AppSettings();
        return Current;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            var json = JsonSerializer.Serialize(Current, JsonOptions);
            // Replaced in one step, so a sudden shutdown cannot leave half a file.
            var draft = SettingsFilePath + ".new";
            File.WriteAllText(draft, json);
            File.Move(draft, SettingsFilePath, overwrite: true);
        }
        catch
        {
            // Best-effort persistence
        }
    }
}
