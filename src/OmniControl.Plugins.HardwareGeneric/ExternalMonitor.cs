using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace OmniControl.Plugins.HardwareGeneric;

/// <summary>
/// After a sleep an external monitor may stay black although Windows believes it is on: the graphics card and the monitor
/// have lost each other, and only a new connection helps. Here the monitor is left out of the desktop for a moment and
/// taken back, which is what pulling the cable does.
/// </summary>
public static class ExternalMonitor
{
    public enum Outcome { Renewed, NoneOutside, Denied, Failed }

    // DISPLAYCONFIG_PATH_INFO and DISPLAYCONFIG_MODE_INFO of the Windows display API.
    public const int PathSize = 72, ModeSize = 64;
    private const int PathTechnology = 36, SourceModeIndex = 12, ModeKind = 0, SourcePosition = 28;
    private const uint OnlyActive = 2, Apply = 0x80, Supplied = 0x20, AllowChanges = 0x400, LastSaved = 0xF;
    private const int AccessDenied = 5;
    private static readonly object Gate = new();

    /// <summary>The panel of the laptop itself: internal, LVDS, embedded DisplayPort and embedded UDI.</summary>
    public static bool IsBuiltIn(uint technology) => technology is 0x80000000 or 6 or 11 or 13;

    /// <summary>The paths of the laptop's own panel out of all active ones, and how many are outside.</summary>
    public static (byte[] Own, int Outside) Split(ReadOnlySpan<byte> paths)
    {
        var own = new List<byte>();
        int outside = 0;
        for (int at = 0; at + PathSize <= paths.Length; at += PathSize)
        {
            var path = paths.Slice(at, PathSize);
            if (IsBuiltIn(BinaryPrimitives.ReadUInt32LittleEndian(path[PathTechnology..]))) own.AddRange(path.ToArray());
            else outside++;
        }
        return (own.ToArray(), outside);
    }

    /// <summary>Windows wants a screen in the corner of the desktop, so the only one left is put there.</summary>
    public static byte[] AtCorner(ReadOnlySpan<byte> modes, ReadOnlySpan<byte> path)
    {
        var moved = modes.ToArray();
        uint index = BinaryPrimitives.ReadUInt32LittleEndian(path[SourceModeIndex..]);
        // All ones mean "no mode".
        if (index >= moved.Length / ModeSize) return moved;
        int at = (int)index * ModeSize;
        if (moved[at + ModeKind] == 1) moved.AsSpan(at + SourcePosition, 8).Clear();
        return moved;
    }

    public static Outcome Renew()
    {
        lock (Gate)
        {
            if (Read(out int refusal) is not var (paths, modes)) return Told(refusal);
            var (own, outside) = Split(paths);
            // With the lid closed the monitor is the only screen, and Windows does not allow none.
            if (outside == 0 || own.Length == 0) return Outcome.NoneOutside;
            int error = Set(own, own.Length == PathSize ? AtCorner(modes, own) : modes);
            if (error != 0) return Told(error);
            Thread.Sleep(1500);
            // Whatever happens, the monitor must come back.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (Set(paths, modes) == 0) return Outcome.Renewed;
                Thread.Sleep(1000);
            }
            return SetDisplayConfig(0, null, 0, null, Apply | LastSaved) == 0 ? Outcome.Renewed : Outcome.Failed;
        }
    }

    /// <summary>A locked Windows refuses both to tell and to change the screens. That is a reason to wait, not a failure.</summary>
    internal static Outcome Told(int error) => error == AccessDenied ? Outcome.Denied : Outcome.Failed;

    private static int Set(byte[] paths, byte[] modes)
        => SetDisplayConfig((uint)(paths.Length / PathSize), paths, (uint)(modes.Length / ModeSize), modes, Apply | Supplied | AllowChanges);

    internal static (byte[] Paths, byte[] Modes)? Read() => Read(out _);

    private static (byte[] Paths, byte[] Modes)? Read(out int error)
    {
        error = 0;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if ((error = GetDisplayConfigBufferSizes(OnlyActive, out uint p, out uint m)) != 0) return null;
            var (paths, modes) = (new byte[p * PathSize], new byte[m * ModeSize]);
            // The number of screens may change between the two calls.
            if ((error = QueryDisplayConfig(OnlyActive, ref p, paths, ref m, modes, IntPtr.Zero)) == 0)
                return (paths[..(int)(p * PathSize)], modes[..(int)(m * ModeSize)]);
        }
        return null;
    }

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] byte[] paths, ref uint modeCount, [Out] byte[] modes, IntPtr topology);
    [DllImport("user32.dll")] private static extern int SetDisplayConfig(uint pathCount, byte[]? paths, uint modeCount, byte[]? modes, uint flags);
}
