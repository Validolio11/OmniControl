using System.Buffers.Binary;
using OmniControl.Core.Models;

namespace OmniControl.Plugins.Rgb;

/// <summary>USB HID Lighting and Illumination (0x59), eight-slot LampMultiUpdate reports.</summary>
public sealed class KeyboardLamps
{
    public const int ReportSize = 51;
    private const int Slots = 8;
    private const int FirstColor = 3 + Slots * 2;
    private readonly byte[][] _reports;
    public IReadOnlyList<KeyLight> Points { get; }
    public KeyboardSize Size { get; }
    /// <summary>The same lamps in millimetres from the middle.</summary>
    public IReadOnlyList<KeyPlace> Places { get; }
    /// <summary>The lamp nearest to the middle. A mouse shows what this key shows.</summary>
    public KeyPlace Center { get; }
    private readonly Dictionary<byte, KeyPlace> _bindings = new();
    public bool TryPlace(byte usage, out KeyPlace place) => _bindings.TryGetValue(usage, out place);
    public bool HasBindings => _bindings.Count != 0;

    private KeyboardLamps(KeyLight[] points, KeyboardSize size, byte[] usages)
    {
        (Points, Size) = (points, size);
        Places = points.Select(p => new KeyPlace((p.X - 0.5) * size.Width, (p.Y - 0.5) * size.Height)).ToArray();
        Center = Places.MinBy(p => p.X * p.X + p.Y * p.Y);
        for (int i = 0; i < usages.Length; i++)
            if (usages[i] is > 0 and < 255) _bindings.TryAdd(usages[i], Places[i]);
        _reports = new byte[(points.Length + Slots - 1) / Slots][];
        for (int i = 0; i < _reports.Length; i++)
        {
            var report = _reports[i] = new byte[ReportSize];
            report[0] = 4;
            report[1] = (byte)Math.Min(Slots, points.Length - i * Slots);
            // Commit the whole frame once. Unused slots of the last report stay zero.
            if (i == _reports.Length - 1) report[2] = 1;
            for (int j = 0; j < report[1]; j++)
                BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(3 + j * 2), (ushort)(i * Slots + j));
        }
    }

    /// <summary>Read one cycle of the receiver's auto-incrementing lamp list, without changing its mode.</summary>
    public static KeyboardLamps? Read(int count, uint width, uint height, Action<byte[]> readFeature)
    {
        if (count is < 2 or > 256 || width == 0 || height == 0) return null;
        var points = new KeyLight[count];
        var seen = new bool[count];
        var usages = new byte[count];
        byte[] buffer = new byte[ReportSize];
        for (int i = 0; i < count; i++)
        {
            Array.Clear(buffer);
            buffer[0] = 3;
            readFeature(buffer);
            int id = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(1));
            uint x = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(3));
            uint y = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(7));
            if (buffer[0] != 3 || id >= count || seen[id] || x > width || y > height ||
                buffer[27] != 1 || BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(23)) != uint.MaxValue)
                return null;
            seen[id] = true;
            usages[id] = buffer[28]; // LampInputBinding, keyboard usage page
            points[id] = new KeyLight((double)x / width, (double)y / height);
        }
        return points.Any(p => p.X != points[0].X) ? new KeyboardLamps(points, new KeyboardSize(width / 1000.0, height / 1000.0), usages) : null;
    }

    /// <summary>Reuses the packet buffers. The caller holds the device lock until all reports have been sent.</summary>
    public byte[][] Render(LightBrush brush, double now) => Render(brush, now, default);

    internal byte[][] Render(LightBrush brush, double now, KeyFrame frame)
    {
        for (int i = 0; i < Places.Count; i++)
        {
            var c = frame.Paint(brush.At(now, Places[i].X, Places[i].Y), Places[i]).ForLamps();
            var data = _reports[i / Slots];
            int at = FirstColor + i % Slots * 4;
            (data[at], data[at + 1], data[at + 2]) = (c.R, c.G, c.B);
            data[at + 3] = 255;
        }
        return _reports;
    }
}
