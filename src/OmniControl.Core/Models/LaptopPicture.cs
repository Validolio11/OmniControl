namespace OmniControl.Core.Models;

/// <summary>
/// How an AORUS 16X looks from above, in millimetres. The keyboard has only three lights, but a picture of three blocks
/// is not recognised as one, so the preview shows its keys in the colours those lights give them.
/// </summary>
public static class LaptopPicture
{
    public readonly record struct Piece(double X, double Y, double Width, double Height);

    private const double Gap = 2.6;
    /// <summary>Key widths, row by row. Every row but the first ends with the column Home to End.</summary>
    private static readonly double[][] Rows =
    {
        Row(15, 0.993),
        Row(13, 1, 1.9, 1),
        new[] { 1.5 }.Concat(Row(12, 1, 1.4, 1)).ToArray(),
        new[] { 1.75 }.Concat(Row(11, 1, 2.15, 1)).ToArray(),
        new[] { 2.3 }.Concat(Row(10, 1, 1.6, 1, 1)).ToArray(),
        new[] { 1.2, 1, 1, 1, 5.6, 1, 1, 1.1, 1, 1, 1 }
    };
    private const double Columns = 15.9, FirstRow = 0.6;

    /// <summary>The keys within the lit field of the keyboard.</summary>
    public static IReadOnlyList<Piece> Keys(double width, double height)
    {
        var keys = new List<Piece>();
        double column = width / Columns, row = height / (Rows.Length - 1 + FirstRow), y = 0;
        for (int r = 0; r < Rows.Length; r++)
        {
            double x = 0, h = r == 0 ? row * FirstRow : row;
            foreach (double units in Rows[r])
            {
                keys.Add(new Piece(x + Gap / 2, y + Gap / 2, units * column - Gap, h - Gap));
                x += units * column;
            }
            y += h;
        }
        return keys;
    }

    /// <summary>The colour between the lights: each one fills its own area, and the neighbours mix only near the border.</summary>
    public static RgbColor Between(IReadOnlyList<RgbColor> lights, double x, double width)
    {
        double area = width / lights.Count, soft = area * 0.4;
        int border = (int)Math.Round(x / area);
        if (border <= 0) return lights[0];
        if (border >= lights.Count) return lights[^1];
        double t = Math.Clamp((x - border * area) / soft + 0.5, 0, 1);
        t = t * t * (3 - 2 * t);
        var (a, b) = (lights[border - 1], lights[border]);
        byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * t);
        return new RgbColor(Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B));
    }

    private static double[] Row(int count, double width, params double[] rest) => Enumerable.Repeat(width, count).Concat(rest).ToArray();
}
