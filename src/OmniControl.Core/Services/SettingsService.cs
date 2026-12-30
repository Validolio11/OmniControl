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
        _isUnread = false;
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = ReadPatiently();
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    Current = Complete(loaded);
                    return Current;
                }
            }
        }
        catch
        {
            // The defaults will be saved over it, so the unreadable file is kept aside, now or before the first save.
            _isUnread = !KeepAside();
        }

        Current = new AppSettings();
        return Current;
    }

    private bool _isUnread;

    private bool KeepAside()
    {
        try { File.Copy(SettingsFilePath, SettingsFilePath + ".broken", overwrite: true); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>An antivirus or a backup may hold the file for a moment, just when the program starts with Windows.</summary>
    private string ReadPatiently()
    {
        for (int i = 0; ; i++)
        {
            try { return File.ReadAllText(SettingsFilePath); }
            catch (IOException) when (i < 10) { Thread.Sleep(100); }
        }
    }

    /// <summary>A list written as null, by hand or by another version, is an empty one.</summary>
    private static AppSettings Complete(AppSettings loaded)
    {
        var usual = new AppSettings();
        foreach (var property in typeof(AppSettings).GetProperties())
            if (property.CanWrite && !property.PropertyType.IsValueType && property.GetValue(loaded) == null && property.GetValue(usual) is { } value) property.SetValue(loaded, value);
        return loaded;
    }

    private readonly object _saving = new();

    public void Save()
    {
        // The window and the work behind it may save at the same moment, and both write the same draft.
        lock (_saving) Write();
    }

    private void Write()
    {
        // What could not be read must not be lost: without a copy of it nothing is written.
        if (_isUnread && File.Exists(SettingsFilePath) && !KeepAside()) return;
        _isUnread = false;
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
