using OmniControl.Core.Models;

namespace OmniControl.Plugins.Gigabyte;

/// <summary>
/// A curve as the laptop keeps it: fifteen steps, each with the temperature it begins at and a speed from 0 to 229.
/// The first one begins at zero and holds for a cold laptop. An AORUS 16X came with
/// 0:57 50:68 53:80 56:91 59:103 62:114 65:125 68:137 71:148 74:160 77:171 80:183 83:194 86:206 89:229.
/// </summary>
public static class FanTable
{
    public const int Steps = 15;
    public const double FullSpeed = 229;

    /// <summary>
    /// Quiet, but never still: a fan that stops and starts again is heard more than one that turns slowly all the time.
    /// It stays low while the laptop is only warm and is at full speed well before the processor has to slow down.
    /// </summary>
    public static readonly IReadOnlyList<FanCurvePoint> Quiet = new FanCurvePoint[]
    {
        new(66, 23), new(75, 27), new(80, 34), new(84, 52), new(87, 74), new(90, 100)
    };

    // Measured with the microphone of an AORUS 16X, from 500 to 3000 Hz, compared with 22%: 30% +4 dB, 38% +15, 48% +15, 60% +18,
    // 78% +24, 100% +28. Up to 30% the fans are hardly heard, and at 38% they suddenly are, so the calm modes stay below that
    // up to 76 degrees. Opening a program takes the processor from 60 to 80 for a second or two, and that must not be heard. All
    // the steps of the laptop then lie close together above it, so real heat raises the fans gradually.

    /// <summary>
    /// Hardly heard in ordinary work and quick to answer real heat. The laptop climbs one step at a time, two to four seconds each,
    /// however hot it is: with fifteen steps in a row the processor stood at 95 degrees while the fans were still at 30%. So every
    /// point here is one step of the laptop, and full speed is six of them away.
    /// </summary>
    public static readonly IReadOnlyList<FanCurvePoint> Balance = new FanCurvePoint[]
    {
        new(60, 27), new(70, 30), new(77, 42), new(80, 56), new(84, 74), new(87, 88), new(90, 100)
    };

    /// <summary>
    /// A little more air than the balance and half of the way still above it. With the graphics card at its full 120 W the balance held
    /// 78 degrees at 45%, and a stronger curve 72 degrees at 67%, which was too loud for the user; this one settles between them.
    /// </summary>
    public static readonly IReadOnlyList<FanCurvePoint> Game = new FanCurvePoint[]
    {
        new(55, 36), new(66, 42), new(73, 50), new(77, 60), new(81, 74), new(85, 90), new(88, 100)
    };

    /// <summary>Nearly everything from the beginning and everything while it is hot.</summary>
    public static readonly IReadOnlyList<FanCurvePoint> Most = new FanCurvePoint[]
    {
        new(45, 85), new(60, 90), new(72, 96), new(78, 100), new(90, 100)
    };

    public static IReadOnlyList<FanCurvePoint> For(PerformanceProfile profile) => profile switch
    {
        PerformanceProfile.Silent => Quiet,
        PerformanceProfile.Performance => Game,
        PerformanceProfile.Turbo => Most,
        _ => Balance
    };

    /// <summary>What the laptop gets for a profile.</summary>
    public static IReadOnlyList<(byte Temperature, byte Speed)> TableFor(PerformanceProfile profile)
    {
        var points = For(profile);
        return ReferenceEquals(points, Balance) ? Climb(points) : Fill(points);
    }

    /// <summary>Fans never stand still, and a hot laptop gets air whatever was drawn: from here on the least speed rises to everything.</summary>
    public const int Lowest = 20;
    private static readonly FanCurvePoint[] Least = { new(75, Lowest), new(80, 30), new(85, 50), new(90, 100) };

    /// <summary>
    /// A steady speed that the laptop itself gives up when it gets hot. The fixed mode of the controller does not: it stays with
    /// its number at any temperature, also when this program has long been gone.
    /// </summary>
    public static IReadOnlyList<FanCurvePoint> Steady(int percent)
    {
        int duty = Math.Clamp(percent, Lowest, 100);
        return new FanCurvePoint[] { new(70, duty), new(78, Math.Max(duty, 45)), new(84, Math.Max(duty, 75)), new(90, 100) };
    }

    /// <summary>
    /// The points as they are, one step each. The first holds for a cold laptop as well; the steps left over lie above the last
    /// point with its speed, where they keep nobody waiting.
    /// </summary>
    private static IReadOnlyList<(byte Temperature, byte Speed)> Climb(IReadOnlyList<FanCurvePoint> points)
        => Enumerable.Range(0, Steps).Select(i =>
        {
            var point = points[Math.Min(i, points.Count - 1)];
            double at = i == 0 ? 0 : point.TemperatureC + Math.Max(0, i - points.Count + 1);
            return ((byte)at, (byte)Math.Round(point.DutyPercent * FullSpeed / 100));
        }).ToList();

    /// <summary>All fifteen steps are filled, or the laptop would go on with old ones behind the new.</summary>
    public static IReadOnlyList<(byte Temperature, byte Speed)> Fill(IReadOnlyList<FanCurvePoint> points)
    {
        var line = points.OrderBy(p => p.TemperatureC).ToList();
        double from = Math.Clamp(line[0].TemperatureC, 30, 80) + 1, to = Math.Clamp(line[^1].TemperatureC, Math.Max(from + Steps, 90), 100);
        var table = new List<(byte Temperature, byte Speed)>();
        double highest = 0;
        for (int i = 0; i < Steps; i++)
        {
            double at = i == 0 ? 0 : Math.Round(from + (to - from) * (i - 1) / (Steps - 2));
            // More heat never means less air.
            highest = Math.Max(highest, Math.Clamp(DutyAt(line, at), DutyAt(Least, at), 100));
            table.Add(((byte)at, (byte)Math.Round(highest * FullSpeed / 100)));
        }
        return table;
    }

    private static double DutyAt(IReadOnlyList<FanCurvePoint> line, double temperature)
    {
        for (int i = 1; i < line.Count; i++)
        {
            var (a, b) = (line[i - 1], line[i]);
            if (temperature > b.TemperatureC) continue;
            if (temperature <= a.TemperatureC || b.TemperatureC == a.TemperatureC) return a.DutyPercent;
            return a.DutyPercent + (b.DutyPercent - a.DutyPercent) * (temperature - a.TemperatureC) / (b.TemperatureC - a.TemperatureC);
        }
        return line[^1].DutyPercent;
    }
}
