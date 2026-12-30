using System.Text;
using System.Text.Json;

namespace OmniControl.Plugins.Gigabyte;

/// <summary>
/// Some commands switch the laptop off at once on some BIOS versions; SetTouchPad did on an AORUS 16X.
/// Each command is written to disk before it is sent. When Windows started again before the note was taken
/// back, the command is blamed and not sent any more.
/// </summary>
public sealed class BiosGuard(string file, Func<DateTime>? bootTime = null)
{
    /// <summary>The only commands the program may send. SetTouchPad must never return to this list.</summary>
    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>
    {
        "BlockWinkey", "SetAutoFanStatus", "SetChargePolicy", "SetChargeStop", "SetDynamicBoostStatus", "SetFanIndexValue",
        "SetFixedFanSpeed", "SetFixedFanStatus", "SetGPUFanDuty", "SetKeyBoardBackLight", "SetLightBar", "SetRGBLed", "SetSmartCool", "SetStepFanStatus"
    };

    private sealed record Note(string? Pending, DateTime SentAt, List<string> Blocked);

    private readonly Func<DateTime> _bootTime = bootTime ?? (() => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64));
    private readonly object _sync = new();
    private Note _note = new(null, default, new());

    /// <summary>The command that was running when the computer went off, found at this start.</summary>
    public string? Blamed { get; private set; }

    public void Load()
    {
        lock (_sync)
        {
            try { if (File.Exists(file)) _note = JsonSerializer.Deserialize<Note>(File.ReadAllText(file)) ?? _note; }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return; }
            if (_note.Pending is not { } last) return;
            // Without a restart the program was only closed by force, and the command is innocent.
            if (_bootTime() > _note.SentAt)
            {
                Blamed = last;
                if (!_note.Blocked.Contains(last)) _note.Blocked.Add(last);
            }
            Write(_note with { Pending = null });
        }
    }

    public bool MaySend(string command)
    {
        lock (_sync) return Allowed.Contains(command) && !_note.Blocked.Contains(command);
    }

    /// <summary>False when the note cannot be saved: then the command must not be sent either.</summary>
    public bool Before(string command)
    {
        lock (_sync) return Write(_note with { Pending = command, SentAt = DateTime.UtcNow });
    }

    public void Survived()
    {
        lock (_sync) if (_note.Pending != null) Write(_note with { Pending = null });
    }

    private bool Write(Note note)
    {
        _note = note;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            // Past the cache of Windows: the power may be gone a moment later.
            using var stream = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
            stream.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(note)));
            stream.Flush(flushToDisk: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
