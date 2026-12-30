using OmniControl.Core.Models;

namespace OmniControl.Plugins.Rgb;

/// <summary>One non-overlapping frame for all LampArrays with the same minimum interval.</summary>
internal sealed class LampFrameClock(int intervalMs)
{
    private readonly object _gate = new();
    private Action<double>? _paint;
    private CancellationTokenSource? _running;

    public Playback Join(Action<double> paint, Action close, bool keyboard, Action? failed = null)
    {
        var session = new Playback(this, paint, close, failed);
        lock (_gate)
        {
            // Send the multi-report keyboard first. Its final report commits the colour,
            // so the mouse needs only one more report to display the same frame.
            _paint = keyboard ? session.Paint + _paint : _paint + session.Paint;
            if (_running == null)
            {
                _running = new CancellationTokenSource();
                _ = RunAsync(_running.Token);
            }
        }
        return session;
    }

    private void Leave(Playback session)
    {
        lock (_gate)
        {
            _paint -= session.Paint;
            if (_paint != null) return;
            _running?.Cancel();
            _running?.Dispose();
            _running = null;
        }
    }

    private async Task RunAsync(CancellationToken stop)
    {
        try
        {
            // Give devices opened together a chance to join the first frame.
            await Task.Delay(25, stop).ConfigureAwait(false);
            while (!stop.IsCancellationRequested)
            {
                Action<double>? paint;
                lock (_gate) paint = stop.IsCancellationRequested ? null : _paint;
                // Never hold the registry lock during I/O. Joining devices sample the
                // current phase without restarting the other devices at frame zero.
                paint?.Invoke(LightingPattern.Now);
                await Task.Delay(intervalMs, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    internal sealed class Playback(LampFrameClock clock, Action<double> send, Action close, Action? failed) : IDisposable
    {
        private readonly object _gate = new();
        private readonly TaskCompletionSource<bool> _first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _stopped;
        public bool IsPlaying => !_stopped && _first.Task is { IsCompletedSuccessfully: true, Result: true };

        public Task<bool> FirstFrame => _first.Task;

        internal void Paint(double timestamp)
        {
            lock (_gate)
            {
                // A previous effect may still be in the clock's snapshot after a switch.
                if (_stopped) return;
                try
                {
                    send(timestamp);
                    _first.TrySetResult(true);
                }
                catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
                {
                    // An unplugged device must not stop the rest of the frame.
                    Dispose();
                    failed?.Invoke();
                }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_stopped) return;
                _stopped = true;
                clock.Leave(this);
                _first.TrySetResult(false);
                try { close(); } catch (IOException) { }
            }
        }
    }
}
