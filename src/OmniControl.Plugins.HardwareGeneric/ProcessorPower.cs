using System.Runtime.InteropServices;

namespace OmniControl.Plugins.HardwareGeneric;

/// <summary>Power of the whole processor in watts, as Windows measures it. No driver of our own is needed.</summary>
public sealed class ProcessorPower : IDisposable
{
    private const string Counter = @"\Energy Meter(RAPL_Package0_PKG)\Power";
    private const uint AsDouble = 0x200;
    private readonly object _sync = new();
    private IntPtr _query, _counter;

    public ProcessorPower()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) return;
        // Older systems do not have the counter; then the reading stays empty.
        if (PdhAddEnglishCounterW(_query, Counter, IntPtr.Zero, out _counter) != 0)
        {
            PdhCloseQuery(_query);
            (_query, _counter) = (IntPtr.Zero, IntPtr.Zero);
        }
        else PdhCollectQueryData(_query);
    }

    /// <summary>Average since the previous reading. The first one after the start may be empty.</summary>
    public double? Read()
    {
        lock (_sync)
        {
            if (_counter == IntPtr.Zero || _query == IntPtr.Zero || PdhCollectQueryData(_query) != 0) return null;
            return PdhGetFormattedCounterValue(_counter, AsDouble, out _, out var value) == 0 && value.Status <= 1 && value.Number > 0
                ? Math.Round(value.Number / 1000, 1) : null; // reported in milliwatts
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_query == IntPtr.Zero) return;
            PdhCloseQuery(_query);
            (_query, _counter) = (IntPtr.Zero, IntPtr.Zero);
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Value { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double Number; }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? source, IntPtr data, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr data, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out Value value);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
}
