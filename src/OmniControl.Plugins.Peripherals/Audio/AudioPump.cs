using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>Takes what Windows plays to one output, runs it through the equalizer and plays it on another.</summary>
public sealed class AudioPump : IDisposable
{
    private const AudioClientStreamFlags Convert = AudioClientStreamFlags.EventCallback | AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality;
    private const long BufferTime = 400_000; // 40 ms in 100 ns units
    private static readonly TimeSpan IdleAfter = TimeSpan.FromSeconds(5);

    private readonly string _sourceId, _targetId;
    private readonly ManualResetEvent _stop = new(false);
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _thread;
    private volatile IReadOnlyList<double> _gains;
    private volatile EqFilter? _filter;

    /// <summary>The sound stopped by itself, for example because a device was unplugged.</summary>
    public event Action? Broken;

    /// <summary>Times the output ran dry while sound was playing.</summary>
    public int Dropouts { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool IsAlive => _thread.IsAlive;

    public AudioPump(string sourceId, string targetId, IReadOnlyList<double> gains)
    {
        (_sourceId, _targetId, _gains) = (sourceId, targetId, gains);
        _thread = new Thread(Run) { IsBackground = true, Name = "Equalizer", Priority = ThreadPriority.Highest };
    }

    /// <summary>Completes when both devices are open, or throws when one cannot be opened.</summary>
    public Task StartAsync()
    {
        _thread.Start();
        return _started.Task;
    }

    public void SetGains(IReadOnlyList<double> gains)
    {
        _gains = gains;
        _filter?.SetGains(gains);
    }

    private void Run()
    {
        uint task = 0;
        IntPtr boost = AvSetMmThreadCharacteristicsW("Pro Audio", ref task);
        try { Pump(); }
        catch (Exception ex)
        {
            if (!_started.TrySetException(ex) && !_stop.WaitOne(0)) Task.Run(() => Broken?.Invoke());
        }
        finally
        {
            IsPlaying = false;
            if (boost != IntPtr.Zero) AvRevertMmThreadCharacteristics(boost);
        }
    }

    private void Pump()
    {
        using var devices = new MMDeviceEnumerator();
        using var source = devices.GetDevice(_sourceId);
        using var target = devices.GetDevice(_targetId);
        using var output = target.AudioClient;
        using var input = source.AudioClient;
        using var heard = new AutoResetEvent(false);
        using var needed = new AutoResetEvent(false);

        // Both sides use the rate of the real output, so Windows converts at most once.
        int rate = output.MixFormat.SampleRate;
        var format = WaveFormat.CreateIeeeFloatWaveFormat(rate, 2);
        output.Initialize(AudioClientShareMode.Shared, Convert, BufferTime, 0, format, Guid.Empty);
        input.Initialize(AudioClientShareMode.Shared, Convert | AudioClientStreamFlags.Loopback, BufferTime, 0, format, Guid.Empty);
        output.SetEventHandle(needed.SafeWaitHandle.DangerousGetHandle());
        input.SetEventHandle(heard.SafeWaitHandle.DangerousGetHandle());
        var capture = input.AudioCaptureClient;
        var render = output.AudioRenderClient;

        int block = rate / 100, queue = Math.Min(output.BufferSize, block * 2);
        var ring = new StereoRing(1 << 15);
        var undo = new VolumeUndo();
        var volume = source.AudioEndpointVolume;
        var filter = new EqFilter(rate);
        filter.SetGains(_gains);
        _filter = filter;
        filter.SetGains(_gains);
        var buffer = new float[Math.Max(output.BufferSize, input.BufferSize) * 2];
        double level = block, lastSound = double.NegativeInfinity;
        bool playing = false, filling = true;
        var clock = System.Diagnostics.Stopwatch.StartNew();

        input.Start();
        _started.TrySetResult();
        var signals = new WaitHandle[] { _stop, heard, needed };
        try
        {
            while (WaitHandle.WaitAny(signals, 1000) != 0)
            {
                double now = clock.Elapsed.TotalSeconds;
                float louder = undo.Next(volume.MasterVolumeLevel);
                while (capture.GetNextPacketSize() > 0)
                {
                    IntPtr data = capture.GetBuffer(out int frames, out var flags);
                    var span = buffer.AsSpan(0, Math.Min(frames * 2, buffer.Length));
                    if ((flags & AudioClientBufferFlags.Silent) != 0) span.Clear();
                    else Marshal.Copy(data, buffer, 0, span.Length);
                    capture.ReleaseBuffer(frames);
                    foreach (ref float sample in span) sample *= louder;
                    if (span.IndexOfAnyExceptInRange(-1e-6f, 1e-6f) >= 0) lastSound = now;
                    if (now - lastSound < IdleAfter.TotalSeconds) ring.Write(span);
                }

                // Nothing plays: let a wireless headset sleep instead of streaming silence to it.
                if (now - lastSound >= IdleAfter.TotalSeconds)
                {
                    if (!playing) continue;
                    output.Stop();
                    output.Reset();
                    ring.Clear();
                    IsPlaying = playing = false;
                    continue;
                }

                if (!playing)
                {
                    if (ring.Available < block) continue;
                    render.GetBuffer(queue);
                    render.ReleaseBuffer(queue, AudioClientBufferFlags.Silent);
                    output.Start();
                    (IsPlaying, playing, filling, level) = (true, true, true, block);
                    continue;
                }

                int room = queue - output.CurrentPadding;
                if (room <= 0) continue;
                if (ring.Available > block * 8) ring.Skip(ring.Available - block * 2);
                if (filling && ring.Available >= room + block) filling = false;

                var part = buffer.AsSpan(0, room * 2);
                if (filling) part.Clear();
                else
                {
                    level += (ring.Available - room - level) * 0.02;
                    double ratio = 1 + Math.Clamp((level - block) / block * 0.002, -0.004, 0.004);
                    if (ring.Read(part, ratio) < room)
                    {
                        // The source stopping looks the same as falling behind; only the second one is a fault.
                        if (now - lastSound < 0.05) Dropouts++;
                        (filling, level) = (true, block);
                    }
                }
                filter.Process(part);
                Marshal.Copy(buffer, 0, render.GetBuffer(room), part.Length);
                render.ReleaseBuffer(room, AudioClientBufferFlags.None);
            }
        }
        finally
        {
            try { input.Stop(); if (playing) output.Stop(); } catch (COMException) { }
        }
    }

    public void Dispose()
    {
        if (_stop.SafeWaitHandle.IsClosed) return;
        _stop.Set();
        // A thread that hangs in a driver still looks at the signal when it wakes up.
        if (!_thread.IsAlive || (Thread.CurrentThread != _thread && _thread.Join(2000))) _stop.Dispose();
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr AvSetMmThreadCharacteristicsW(string task, ref uint index);
    [DllImport("avrt.dll")]
    private static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
}
