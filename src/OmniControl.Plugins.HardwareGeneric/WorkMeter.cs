using System.Runtime.InteropServices;

namespace OmniControl.Plugins.HardwareGeneric;

/// <summary>
/// How hard the processor and the graphics card work, from what Windows counts anyway. No sensor is opened and a sleeping card is
/// never asked anything, so this can go on in the tray for days.
/// </summary>
public sealed class WorkMeter
{
    // The parts of one card: drawing, computing, video.
    private sealed class Card(Luid id, int nodes) { public Luid Id { get; } = id; public long[] Busy { get; } = new long[nodes]; public bool IsFresh = true; }

    private List<Card>? _cards;
    private long _readAt;
    private (long Idle, long All)? _processor;

    /// <summary>The list of cards is made anew with the next reading: one went or came back.</summary>
    public void Forget() => _cards = null;

    /// <summary>Percent since the previous reading. The first one, and whatever Windows does not tell, is null.</summary>
    public (double? Processor, double? Card) Read() => (ReadProcessor(), ReadCards());

    private double? ReadProcessor()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user)) return null;
        // The time of the kernel has the idle time in it.
        var now = (Idle: idle, All: kernel + user);
        var before = _processor;
        _processor = now;
        return before is { } b && now.All > b.All ? Math.Clamp(100 - 100.0 * (now.Idle - b.Idle) / (now.All - b.All), 0, 100) : null;
    }

    private double? ReadCards()
    {
        _cards ??= FindCards();
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double passed = System.Diagnostics.Stopwatch.GetElapsedTime(_readAt, now).Ticks;
        _readAt = now;
        double? most = null;
        foreach (var card in _cards)
        {
            for (int node = 0; node < card.Busy.Length; node++)
            {
                // The driver was replaced or the card has no power any more.
                if (BusyTime(card.Id, node) is not { } busy) { _cards = null; return null; }
                double share = Math.Clamp(100 * (busy - card.Busy[node]) / passed, 0, 100);
                card.Busy[node] = busy;
                if (card.IsFresh) continue;
                // A card at rest runs slowly and looks busy with next to nothing. Its speed is asked for only when it is awake and works.
                if (share >= Noticeable) share *= Speed(card.Id, node) ?? 1;
                most = Math.Max(most ?? 0, share);
            }
            card.IsFresh = false;
        }
        return most;
    }

    private const double Noticeable = 15;

    /// <summary>Real cards only. The one built into the processor heats the processor, and that is seen there.</summary>
    private static List<Card> FindCards()
    {
        var found = new List<Card>();
        var adapters = new Adapter[32];
        var pin = GCHandle.Alloc(adapters, GCHandleType.Pinned);
        try
        {
            var list = new AdapterList { Count = (uint)adapters.Length, Adapters = pin.AddrOfPinnedObject() };
            if (D3DKMTEnumAdapters2(ref list) != 0) return found;
            foreach (var adapter in adapters.Take((int)list.Count))
            {
                uint kind = 0;
                bool isKnown = Ask(adapter.Handle, AdapterType, ref kind);
                // Held open, it would keep the power of the card from being cut.
                Close(adapter.Handle);
                if (!isKnown || (kind & RendersPictures) == 0 || (kind & (IsSoftware | IsBuiltIn)) != 0) continue;
                if (NodeCount(adapter.Id) is > 0 and < 64 and var nodes) found.Add(new Card(adapter.Id, nodes));
            }
        }
        catch (EntryPointNotFoundException) { }
        finally { pin.Free(); }
        return found;
    }

    /// <summary>From 0 to 1, how fast this part of the card runs now.</summary>
    private static double? Speed(Luid card, int node)
    {
        var open = new OpenAdapter { Id = card };
        if (D3DKMTOpenAdapterFromLuid(ref open) != 0) return null;
        try
        {
            var speed = new NodeSpeed { Node = (uint)node };
            return Ask(open.Handle, NodePerformance, ref speed) && speed is { Now: > 0, Most: > 0 } ? Math.Min(1, (double)speed.Now / speed.Most) : null;
        }
        finally { Close(open.Handle); }
    }

    // ===== Windows =====

    private const int AdapterType = 15, NodePerformance = 61;
    private const uint RendersPictures = 1, IsSoftware = 4, IsBuiltIn = 32;

    private static unsafe bool Ask<T>(uint adapter, int what, ref T answer) where T : unmanaged
    {
        fixed (T* to = &answer)
        {
            var question = new Question { Adapter = adapter, What = what, Answer = (IntPtr)to, Size = (uint)sizeof(T) };
            return D3DKMTQueryAdapterInfo(ref question) == 0;
        }
    }

    private static void Close(uint adapter) => D3DKMTCloseAdapter(ref adapter);

    private static int? NodeCount(Luid card)
    {
        var statistics = new Statistics { Id = card };
        return D3DKMTQueryStatistics(ref statistics) == 0 ? (int)(statistics.First >> 32) : null;
    }

    private static long? BusyTime(Luid card, int node)
    {
        var statistics = new Statistics { What = 5, Id = card, Node = (uint)node };
        return D3DKMTQueryStatistics(ref statistics) == 0 ? statistics.First : null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] private struct Adapter { public uint Handle; public Luid Id; public uint Sources; public int IsPreferred; }
    [StructLayout(LayoutKind.Sequential)] private struct AdapterList { public uint Count; public IntPtr Adapters; }
    [StructLayout(LayoutKind.Sequential)] private struct OpenAdapter { public Luid Id; public uint Handle; }
    [StructLayout(LayoutKind.Sequential)] private struct Question { public uint Adapter; public int What; public IntPtr Answer; public uint Size; }
    /// <summary>D3DKMT_NODE_PERFDATA.</summary>
    [StructLayout(LayoutKind.Sequential)] private struct NodeSpeed { public uint Node, Physical; public ulong Now, Most, MostOverclocked; public uint Voltage, MostVoltage, MostVoltageOverclocked; public ulong MostTransition; }
    /// <summary>D3DKMT_QUERYSTATISTICS: the answer begins with the number of segments and of nodes, or with the running time of one node.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 808)] private struct Statistics { [FieldOffset(0)] public int What; [FieldOffset(4)] public Luid Id; [FieldOffset(24)] public long First; [FieldOffset(800)] public uint Node; }

    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("gdi32.dll")] private static extern int D3DKMTEnumAdapters2(ref AdapterList list);
    [DllImport("gdi32.dll")] private static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter open);
    [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(ref uint adapter);
    [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(ref Question question);
    [DllImport("gdi32.dll")] private static extern int D3DKMTQueryStatistics(ref Statistics statistics);
}
