using System.Reflection;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>
/// Microphone, network, silent output. "Stereo Mix" hears that output, and programs hear "Stereo Mix". The microphone is open
/// and the network works only while a program listens.
/// </summary>
internal sealed class VoicePump : IDisposable
{
    private const AudioClientStreamFlags Flags = AudioClientStreamFlags.EventCallback | AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality;
    private const long BufferTime = 400_000; // 40 ms in 100 ns units
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(250), LeaveAfter = TimeSpan.FromSeconds(3);

    private readonly string _carrierId, _mixId;
    private readonly ManualResetEvent _stop = new(false);
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _thread;

    public string MicrophoneId { get; }
    public bool IsAlive => _thread.IsAlive;
    /// <summary>A program listens now.</summary>
    public bool IsWorking { get; private set; }
    /// <summary>Times the output ran dry.</summary>
    public int Dropouts { get; private set; }
    /// <summary>Times Windows lost a piece of the microphone before it got here.</summary>
    public int Gaps { get; private set; }
    public event Action? Broken;

    public VoicePump(string microphoneId, string carrierId, string mixId)
    {
        (MicrophoneId, _carrierId, _mixId) = (microphoneId, carrierId, mixId);
        _thread = new Thread(Run) { IsBackground = true, Name = "Voice", Priority = ThreadPriority.Highest };
    }

    /// <summary>Completes when the way is measured and open, or throws.</summary>
    public Task StartAsync()
    {
        _thread.Start();
        return _started.Task;
    }

    private void Run()
    {
        uint task = 0;
        IntPtr boost = AvSetMmThreadCharacteristicsW("Pro Audio", ref task);
        try { Work(); }
        catch (Exception ex)
        {
            if (!_started.TrySetException(ex) && !_stop.WaitOne(0)) Task.Run(() => Broken?.Invoke());
        }
        finally
        {
            IsWorking = false;
            if (boost != IntPtr.Zero) AvRevertMmThreadCharacteristics(boost);
        }
    }

    private void Work()
    {
        using var devices = new MMDeviceEnumerator();
        using var carrier = devices.GetDevice(_carrierId);
        using var mix = devices.GetDevice(_mixId);
        var volume = carrier.AudioEndpointVolume;
        var filter = new EqFilter(VoiceNet.Rate);
        filter.SetGains(Tune(carrier, mix));
        using var net = new VoiceNet();
        _started.TrySetResult();

        while (!_stop.WaitOne(Look))
        {
            if (!volume.Mute) volume.Mute = true;
            if (!IsHeard(mix)) continue;
            IsWorking = true;
            net.Reset();
            Pass(devices, carrier, mix, volume, filter, net);
            IsWorking = false;
        }
    }

    /// <summary>Sends the chord through the silent output, sets the level of the mix and returns the gains for the filter.</summary>
    private static double[] Tune(MMDevice carrier, MMDevice mix)
    {
        using var output = Open(carrier, 2, BufferTime * 5);
        using var input = Open(mix, 2, BufferTime * 5);
        var chord = VoiceTone.Chord(VoiceNet.Rate * 6 / 10, VoiceNet.Rate);
        var heard = new List<float>();
        var (render, capture) = (output.AudioRenderClient, input.AudioCaptureClient);
        int played = 0;
        input.Start();
        output.Start();
        while (played < chord.Length)
        {
            int room = Math.Min(output.BufferSize - output.CurrentPadding, chord.Length - played);
            if (room > 0)
            {
                var part = new float[room * 2];
                for (int i = 0; i < room; i++, played++) part[i * 2] = part[i * 2 + 1] = chord[played];
                Marshal.Copy(part, 0, render.GetBuffer(room), part.Length);
                render.ReleaseBuffer(room, AudioClientBufferFlags.None);
            }
            while (capture.GetNextPacketSize() > 0)
            {
                IntPtr data = capture.GetBuffer(out int frames, out var flags);
                var part = new float[frames * 2];
                if ((flags & AudioClientBufferFlags.Silent) == 0) Marshal.Copy(data, part, 0, part.Length);
                capture.ReleaseBuffer(frames);
                for (int i = 0; i < frames; i++) heard.Add((part[i * 2] + part[i * 2 + 1]) / 2);
            }
            Thread.Sleep(5);
        }
        output.Stop();
        input.Stop();
        // The beginning is still silent or swinging in.
        var steady = CollectionsMarshal.AsSpan(heard);
        steady = steady[Math.Max(0, steady.Length - VoiceNet.Rate / 4)..];
        var levels = VoiceTone.Measure(steady, VoiceNet.Rate) ?? throw new MixIsDeafException();
        var (gains, missing) = VoiceTone.Undo(levels, VoiceNet.Rate);
        var level = mix.AudioEndpointVolume;
        level.MasterVolumeLevel = (float)Math.Clamp(level.MasterVolumeLevel + missing, level.VolumeRange.MinDecibels, level.VolumeRange.MaxDecibels);
        return gains;
    }

    /// <summary>Some other program records from the mix.</summary>
    private static bool IsHeard(MMDevice mix)
    {
        var manager = mix.AudioSessionManager;
        manager.RefreshSessions();
        var sessions = manager.Sessions;
        for (int i = 0; i < sessions.Count; i++)
        {
            using var session = sessions[i];
            if (session.State == AudioSessionState.AudioSessionStateActive && session.GetProcessID != Environment.ProcessId) return true;
        }
        return false;
    }

    private void Pass(MMDeviceEnumerator devices, MMDevice carrier, MMDevice mix, AudioEndpointVolume volume, EqFilter filter, VoiceNet net)
    {
        using var microphone = devices.GetDevice(MicrophoneId);
        using var output = Open(carrier, 2, BufferTime);
        using var input = Open(microphone, 1, BufferTime, isRaw: false, isListening: true);
        using var spoken = new AutoResetEvent(false);
        using var needed = new AutoResetEvent(false);
        input.SetEventHandle(spoken.SafeWaitHandle.DangerousGetHandle());
        output.SetEventHandle(needed.SafeWaitHandle.DangerousGetHandle());
        var (capture, render) = (input.AudioCaptureClient, output.AudioRenderClient);

        int block = VoiceNet.Rate / 100, queue = Math.Min(output.BufferSize, block * 2), filled = 0;
        var ring = new StereoRing(1 << 14);
        float[] step = new float[VoiceNet.Step], cleaned = new float[VoiceNet.Step * 4], twice = new float[cleaned.Length * 2], raw = new float[input.BufferSize], part = new float[queue * 2];
        double level = block * 1.5;
        bool filling = true;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan looked = default, heard = default;

        input.Start();
        output.Start();
        try
        {
            var signals = new WaitHandle[] { _stop, spoken, needed };
            while (WaitHandle.WaitAny(signals, 500) != 0)
            {
                var now = clock.Elapsed;
                if (now - looked >= Look)
                {
                    looked = now;
                    // Unmuted, the voice of the user would come out of the laptop at full level.
                    if (!volume.Mute) volume.Mute = true;
                    if (IsHeard(mix)) heard = now;
                    else if (now - heard > LeaveAfter) return;
                }

                while (capture.GetNextPacketSize() > 0)
                {
                    IntPtr data = capture.GetBuffer(out int frames, out var flags);
                    int count = Math.Min(frames, raw.Length);
                    if ((flags & AudioClientBufferFlags.DataDiscontinuity) != 0 && ring.Available > 0) Gaps++;
                    if ((flags & AudioClientBufferFlags.Silent) != 0) Array.Clear(raw, 0, count);
                    else Marshal.Copy(data, raw, 0, count);
                    capture.ReleaseBuffer(frames);
                    for (int i = 0; i < count; i++)
                    {
                        step[filled++] = raw[i];
                        if (filled < step.Length) continue;
                        filled = 0;
                        int ready = net.Clean(step, cleaned);
                        for (int n = 0; n < ready; n++) twice[n * 2] = twice[n * 2 + 1] = cleaned[n];
                        ring.Write(twice.AsSpan(0, ready * 2));
                    }
                }

                int room = queue - output.CurrentPadding;
                if (room <= 0) continue;
                if (ring.Available > block * 8) ring.Skip(ring.Available - block * 2);
                if (filling && ring.Available >= room + block) filling = false;
                var next = part.AsSpan(0, room * 2);
                if (filling) next.Clear();
                else
                {
                    // The clocks of the two devices are never the same.
                    level += (ring.Available - room - level) * 0.02;
                    double ratio = 1 + Math.Clamp((level - block * 1.5) / block * 0.002, -0.004, 0.004);
                    if (ring.Read(next, ratio) < room)
                    {
                        Dropouts++;
                        (filling, level) = (true, block * 1.5);
                    }
                }
                filter.Process(next);
                Marshal.Copy(part, 0, render.GetBuffer(room), next.Length);
                render.ReleaseBuffer(room, AudioClientBufferFlags.None);
            }
        }
        finally
        {
            try { input.Stop(); output.Stop(); } catch (COMException) { }
        }
    }

    // ===== Windows =====

    /// <param name="isRaw">Without the sound effects of Windows and of the maker: they would change the voice.</param>
    private static AudioClient Open(MMDevice device, int channels, long time, bool isRaw = true, bool isListening = false)
    {
        var client = device.AudioClient;
        try
        {
            if (isRaw && Inner?.GetValue(client) is IAudioClient2 second)
            {
                var wish = new Wish { Size = (uint)Marshal.SizeOf<Wish>(), Options = 1 };
                // A device without this answers with an error and is used as it is.
                second.SetClientProperties(ref wish);
            }
            var flags = time == BufferTime ? Flags : Flags & ~AudioClientStreamFlags.EventCallback;
            // An output as the source is what plays there: so the whole way can be tried without a word being said.
            if (isListening && device.DataFlow == DataFlow.Render) flags |= AudioClientStreamFlags.Loopback;
            client.Initialize(AudioClientShareMode.Shared, flags, time, 0, WaveFormat.CreateIeeeFloatWaveFormat(VoiceNet.Rate, channels), Guid.Empty);
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    private static readonly FieldInfo? Inner = typeof(AudioClient).GetFields(BindingFlags.NonPublic | BindingFlags.Instance).FirstOrDefault(f => f.FieldType.Name == "IAudioClient");

    public void Dispose()
    {
        if (_stop.SafeWaitHandle.IsClosed) return;
        _stop.Set();
        if (!_thread.IsAlive || (Thread.CurrentThread != _thread && _thread.Join(3000))) _stop.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] private struct Wish { public uint Size; public int IsOffload, Category, Options; }

    [ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient2
    {
        void Initialize(); void GetBufferSize(); void GetStreamLatency(); void GetCurrentPadding(); void IsFormatSupported(); void GetMixFormat(); void GetDevicePeriod();
        void Start(); void Stop(); void Reset(); void SetEventHandle(); void GetService(); void IsOffloadCapable();
        [PreserveSig] int SetClientProperties(ref Wish wish);
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode)] private static extern IntPtr AvSetMmThreadCharacteristicsW(string task, ref uint index);
    [DllImport("avrt.dll")] private static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
}

/// <summary>"Stereo Mix" does not hear the output next to it.</summary>
internal sealed class MixIsDeafException : Exception;
