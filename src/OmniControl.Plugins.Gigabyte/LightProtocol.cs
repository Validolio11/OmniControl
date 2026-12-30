using OmniControl.Core.Models;

namespace OmniControl.Plugins.Gigabyte;

/// <summary>
/// The language of the light controllers in GIGABYTE and AORUS laptops: feature reports of nine bytes,
/// a zero, seven bytes of the command and a checksum. Nothing here touches a device.
/// </summary>
public static class LightProtocol
{
    public const int ReportLength = 9;
    public const byte MaxLevel = 0x32;
    /// <summary>Reported instead of an effect while the back of the laptop copies the keyboard.</summary>
    public const byte FollowsKeyboard = 0x20;

    private const byte Set = 0x08, Get = 0x88, GetVersion = 0x80, Still = 1, Pulse = 2, Wave = 3, Together = 4, OldCycle = 8, Colours = 9;
    private const byte Speed = 5, AllColours = 8, ToTheRight = 1;

    /// <summary>An effect the controller runs by itself, with one of its seven colours.</summary>
    public static byte[] Effect(byte area, RgbColor color, int percent, RgbEffectMode mode)
    {
        // The colour cycle of older models is accepted by the newer ones but never moves; the wave runs through every colour.
        bool isRainbow = mode is RgbEffectMode.ColorCycle or RgbEffectMode.Wave;
        byte effect = isRainbow ? Wave : mode == RgbEffectMode.Breathing ? Pulse : Still;
        return Report(Set, area, effect, Speed, mode == RgbEffectMode.Off ? (byte)0 : Level(percent), isRainbow ? AllColours : PaletteIndex(color), ToTheRight);
    }

    /// <summary>An exact colour for one lit area of a keyboard.</summary>
    public static byte[] ZoneColour(byte zone, RgbColor color, byte level) => Report(Set, zone, color.R, color.G, color.B, level);

    /// <summary>The colours of the rainbow one after another, the same on every part. One turn takes about 16 s at this speed.</summary>
    public static byte[] CycleTogether(int percent) => Report(Set, 0, Together, 2, Level(percent), AllColours, ToTheRight);

    /// <summary>One exact colour for every part of the back. It has no brightness of its own, so the colour carries it.</summary>
    public static byte[] ExactColour(RgbColor color, int percent)
    {
        byte Part(byte c) => (byte)Math.Round(c * Math.Clamp(percent, 0, 100) / 100.0);
        return Report(Set, 1, Colours, Part(color.R), Part(color.G), Part(color.B));
    }

    public static bool IsExactKept(ReadOnlySpan<byte> sent, ReadOnlySpan<byte> reply)
        => reply.Length >= ReportLength && reply[1] == Get && reply[2..7].SequenceEqual(sent[2..7]);

    public static byte[] VersionQuestion => Report(GetVersion);

    /// <summary>GIGABYTE writes it as 0.1.5: the second byte is ten more than the zero, the third is the rest without a dot.</summary>
    public static int? Version(ReadOnlySpan<byte> reply)
        => reply.Length >= ReportLength && reply[1] == GetVersion ? (reply[2] - 10) * 100 + reply[3] : null;

    public static byte[] Question(byte area) => Report(Get, area);

    /// <summary>The reply leaves the area out: 88, 0, effect, speed, level, colour, direction.</summary>
    public static bool IsKept(ReadOnlySpan<byte> sent, ReadOnlySpan<byte> reply)
        => reply.Length >= ReportLength && reply[1] == Get && reply[3] == sent[3] && reply[5] == sent[5] && reply[6] == sent[6];

    public static bool HasColour(ReadOnlySpan<byte> reply, RgbColor color)
        => reply.Length >= ReportLength && reply[1] == Get && reply[3] == color.R && reply[4] == color.G && reply[5] == color.B;

    /// <summary>The areas show exact colours at this level already.</summary>
    public static bool IsReadyForColours(ReadOnlySpan<byte> reply, byte level)
        => reply.Length >= ReportLength && reply[1] == Get && reply[3] == Colours && reply[5] == level;

    public static bool IsFollowing(ReadOnlySpan<byte> reply)
        => reply.Length >= ReportLength && reply[1] == Get && reply[3] == FollowsKeyboard;

    /// <summary>Models without lit areas: an exact colour in one command, or an effect.</summary>
    public static byte[] Older(RgbColor color, int percent, RgbEffectMode mode)
    {
        if (mode == RgbEffectMode.Off || percent <= 0) return Report(Set, 1);
        byte level = Math.Max((byte)1, Level(percent));
        if (mode == RgbEffectMode.Static) return Report(Set, 1, color.R, color.G, color.B, level);
        byte effect = mode switch { RgbEffectMode.Breathing => Pulse, RgbEffectMode.Wave => Wave, _ => OldCycle };
        return Report(Set, 0, effect, Speed, level, PaletteIndex(color), ToTheRight);
    }

    public static byte Level(int percent) => (byte)Math.Round(Math.Clamp(percent, 0, 100) * MaxLevel / 100.0);

    /// <summary>The nearest of the seven colours: 1 red, 2 green, 3 yellow, 4 blue, 5 orange, 6 purple, 7 white.</summary>
    public static byte PaletteIndex(RgbColor color)
    {
        double max = Math.Max(color.R, Math.Max(color.G, color.B)), range = max - Math.Min(color.R, Math.Min(color.G, color.B));
        if (max == 0 || range / max < 0.22) return 7;
        double hue = 60 * (max == color.R ? (color.G - color.B) / range
            : max == color.G ? (color.B - color.R) / range + 2
            : (color.R - color.G) / range + 4);
        return ((hue + 360) % 360) switch { < 15 or >= 330 => 1, < 42 => 5, < 75 => 3, < 165 => 2, < 255 => 4, _ => 6 };
    }

    /// <summary>Zero, up to seven bytes and what completes them to FF.</summary>
    public static byte[] Report(params byte[] command)
    {
        var report = new byte[ReportLength];
        command.CopyTo(report, 1);
        report[^1] = (byte)(0xFF - command.Sum(b => b));
        return report;
    }
}
