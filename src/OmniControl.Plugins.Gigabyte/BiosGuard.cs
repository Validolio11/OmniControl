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
        "SetFixedFanSpeed", "SetFixedFanStatus", "SetGPUFanDuty", "SetKeyBoardBackLight", "SetLightBar", "SetNvPowerConfig", "SetPEG2orSG2", "SetRGBLed", "SetSmartCool", "SetStepFanStatus"
    };

    /// <summary>
    /// These give the fans back to the laptop. Power may be lost during them by chance, by an empty battery or a held button, and
    /// without them a wrong fan rule could never be undone. So one of them is blocked only when it happens twice.
    /// </summary>
    private static readonly HashSet<string> WayBack = new() { "SetAutoFanStatus", "SetFixedFanStatus", "SetStepFanStatus" };

    private sealed record Note(string? Pending, DateTime SentAt, List<string> Blocked, List<string>? Suspected = null);

    private readonly Func<DateTime> _bootTime = bootTime ?? (() => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64));
    private readonly object _sync = new();
    private Note _note = new(null, default, new());

    public IReadOnlyList<string> Blocked { get { lock (_sync) return _note.Blocked.ToArray(); } }

    /// <summary>The user wants to try them once more.</summary>
    public void Forgive()
    {
        lock (_sync) Write(_note with { Blocked = new(), Suspected = new() });
    }

    /// <summary>The command that was running when the computer went off, found at this start.</summary>
    public string? Blamed { get; private set; }

    public void Load()
    {
        lock (_sync)
        {
            // A whole draft is the newer note: the power went before it took the place of the old one.
            var draft = Read(Draft);
            _note = draft ?? Read(file) ?? _note;
            if (_note.Pending is not { } last)
            {
                if (draft != null) Write(_note);
                return;
            }
            // Without a restart the program was only closed by force, and the command is innocent.
            if (_bootTime() > _note.SentAt)
            {
                Blamed = last;
                var suspected = _note.Suspected ?? new();
                if (WayBack.Contains(last) && !suspected.Contains(last)) _note = _note with { Suspected = new(suspected) { last } };
                else if (!_note.Blocked.Contains(last)) _note.Blocked.Add(last);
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

    private string Draft => file + ".new";

    private static Note? Read(string path)
    {
        try { return File.Exists(path) && JsonSerializer.Deserialize<Note>(File.ReadAllText(path)) is { Blocked: not null } note ? note : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The note in memory changes only together with the one on disk, so a failed write is tried again by the next call.</summary>
    private bool Write(Note note)
    {
        // An antivirus may hold the file for a moment.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (attempt > 0) Thread.Sleep(50);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                // Past the cache of Windows: the power may be gone a moment later. The old note stays whole until the new one is.
                using (var stream = new FileStream(Draft, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough))
                {
                    stream.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(note)));
                    stream.Flush(flushToDisk: true);
                }
                File.Move(Draft, file, overwrite: true);
                _note = note;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        // What was refused must not be found as the newer note at the next start.
        try { File.Delete(Draft); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }
}
