using System.ComponentModel;

namespace OmniControl.Plugins.Gigabyte;

/// <summary>An open device. Apart from the controller so that tests need no hardware.</summary>
public interface ILightPipe : IDisposable
{
    void Write(byte[] report);
    byte[] Read();
}

/// <summary>
/// The only way to a light controller. Its firmware is fragile: commands sent faster than GIGABYTE's own program sends them
/// work for a while and then hang it, and only a loss of power brings it back. So the pace is kept here, for all callers
/// together, and a controller that stops answering is left alone for a while.
/// </summary>
public sealed class LightController(Func<ILightPipe?> open, TimeProvider? time = null, Action<TimeSpan>? sleep = null) : IDisposable
{
    public static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(65), Rest = TimeSpan.FromMinutes(1);
    public const int Patience = 3;

    private readonly object _gate = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Action<TimeSpan> _sleep = sleep ?? Thread.Sleep;
    private ILightPipe? _pipe;
    private long? _last, _restFrom;
    private int _failures;
    private bool _disposed;

    public string LastError { get; private set; } = string.Empty;

    public bool Send(byte[] report) => Use(pipe => { Write(pipe, report); return true; });

    /// <summary>The reply, or null when there is none.</summary>
    public byte[]? Ask(byte[] question) => Use(pipe =>
    {
        Write(pipe, question);
        KeepPace();
        var reply = pipe.Read();
        _last = _time.GetTimestamp();
        return reply;
    });

    private void Write(ILightPipe pipe, byte[] report)
    {
        KeepPace();
        // Counted even when the command fails: the controller may have seen it.
        try { pipe.Write(report); } finally { _last = _time.GetTimestamp(); }
    }

    private void KeepPace()
    {
        if (_last is not { } last) return;
        var left = Pace - _time.GetElapsedTime(last);
        if (left > TimeSpan.Zero) _sleep(left);
    }

    private T? Use<T>(Func<ILightPipe, T> work)
    {
        lock (_gate)
        {
            if (_disposed) return default;
            if (_restFrom is { } from)
            {
                if (_time.GetElapsedTime(from) < Rest) return default;
                _restFrom = null;
            }
            // A pipe kept from before a sleep or an unplugging is dead; that is worth one new try.
            for (bool isOld = _pipe != null; ; isOld = false)
            {
                try
                {
                    if ((_pipe ??= open()) is not { } pipe)
                    {
                        LastError = "Контролер підсвітки не відкривається";
                        return default;
                    }
                    var result = work(pipe);
                    _failures = 0;
                    LastError = string.Empty;
                    return result;
                }
                catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or Win32Exception or UnauthorizedAccessException)
                {
                    LastError = ex.Message;
                    Close();
                    if (++_failures >= Patience)
                    {
                        _failures = 0;
                        _restFrom = _time.GetTimestamp();
                        LastError = "Контролер підсвітки не відповідає";
                        return default;
                    }
                    if (!isOld) return default;
                }
            }
        }
    }

    private void Close()
    {
        try { _pipe?.Dispose(); } catch (Exception ex) when (ex is IOException or ObjectDisposedException or Win32Exception) { }
        _pipe = null;
    }

    public void Dispose() { lock (_gate) { _disposed = true; Close(); } }
}
