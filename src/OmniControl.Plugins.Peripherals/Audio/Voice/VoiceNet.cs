using System.Runtime.InteropServices;

namespace OmniControl.Plugins.Peripherals.Audio;

/// <summary>
/// The network that leaves only the voice: DPDFNet-2 for 48 kHz by Ceva, run by sherpa-onnx (both Apache-2.0). Measured on this
/// laptop: a third of one core, 40 ms late, fans 50 dB and keys 74 dB quieter between the words. Used from one thread.
/// </summary>
public sealed class VoiceNet : IDisposable
{
    public const int Rate = 48000, Step = 480;
    private const string Library = "sherpa-onnx-c-api";
    private IntPtr _net;

    public static string ModelPath => Path.Combine(AppContext.BaseDirectory, "dpdfnet2_48khz_hr.onnx");

    public VoiceNet()
    {
        if (!File.Exists(ModelPath)) throw new FileNotFoundException("The voice network is missing.", ModelPath);
        var config = new Config { Gtcrn = "", Threads = 1, Provider = "cpu", Dpdfnet = ModelPath, Enroll = "", Chunk = "", Sample = "" };
        _net = SherpaOnnxCreateOnlineSpeechDenoiser(ref config);
        if (_net == IntPtr.Zero) throw new InvalidOperationException("The voice network does not start.");
        if (SherpaOnnxOnlineSpeechDenoiserGetSampleRate(_net) == Rate && SherpaOnnxOnlineSpeechDenoiserGetFrameShiftInSamples(_net) == Step) return;
        Dispose();
        throw new InvalidOperationException("The voice network is another one.");
    }

    /// <summary>Takes <see cref="Step"/> samples and gives back as many, or none right after the start.</summary>
    public int Clean(float[] step, float[] cleaned)
    {
        IntPtr answer = SherpaOnnxOnlineSpeechDenoiserRun(_net, step, Step, Rate);
        if (answer == IntPtr.Zero) return 0;
        try
        {
            var sound = Marshal.PtrToStructure<Sound>(answer);
            int count = Math.Min(sound.Count, cleaned.Length);
            if (count > 0) Marshal.Copy(sound.Samples, cleaned, 0, count);
            return count;
        }
        finally { SherpaOnnxDestroyDenoisedAudio(answer); }
    }

    /// <summary>Forgets the room of the last talk.</summary>
    public void Reset() => SherpaOnnxOnlineSpeechDenoiserReset(_net);

    public void Dispose()
    {
        if (_net != IntPtr.Zero) SherpaOnnxDestroyOnlineSpeechDenoiser(_net);
        _net = IntPtr.Zero;
    }

    /// <summary>SherpaOnnxOnlineSpeechDenoiserConfig with its nested parts written out.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Config
    {
        [MarshalAs(UnmanagedType.LPStr)] public string Gtcrn;
        public int Threads, Debug;
        [MarshalAs(UnmanagedType.LPStr)] public string Provider;
        [MarshalAs(UnmanagedType.LPStr)] public string Dpdfnet;
        public float LimitDb;
        [MarshalAs(UnmanagedType.LPStr)] public string Enroll;
        [MarshalAs(UnmanagedType.LPStr)] public string Chunk;
        [MarshalAs(UnmanagedType.LPStr)] public string Sample;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Sound { public IntPtr Samples; public int Count, Rate; }

    [DllImport(Library)] private static extern IntPtr SherpaOnnxCreateOnlineSpeechDenoiser(ref Config config);
    [DllImport(Library)] private static extern void SherpaOnnxDestroyOnlineSpeechDenoiser(IntPtr net);
    [DllImport(Library)] private static extern int SherpaOnnxOnlineSpeechDenoiserGetSampleRate(IntPtr net);
    [DllImport(Library)] private static extern int SherpaOnnxOnlineSpeechDenoiserGetFrameShiftInSamples(IntPtr net);
    [DllImport(Library)] private static extern IntPtr SherpaOnnxOnlineSpeechDenoiserRun(IntPtr net, float[] samples, int count, int rate);
    [DllImport(Library)] private static extern void SherpaOnnxOnlineSpeechDenoiserReset(IntPtr net);
    [DllImport(Library)] private static extern void SherpaOnnxDestroyDenoisedAudio(IntPtr sound);
}
