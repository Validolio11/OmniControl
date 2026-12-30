using OmniControl.Core.Models;

namespace OmniControl.App.ViewModels;

/// <summary>Hue and saturation for the lighting sliders. Brightness is a separate control.</summary>
public static class ColorMath
{
    public static RgbColor FromHue(double hue, double saturation)
    {
        double s = Math.Clamp(saturation, 0, 100) / 100, h = ((hue % 360) + 360) % 360 / 60;
        double x = s * (1 - Math.Abs(h % 2 - 1)), rest = 1 - s;
        var (r, g, b) = (int)h switch
        {
            0 => (s, x, 0d),
            1 => (x, s, 0d),
            2 => (0d, s, x),
            3 => (0d, x, s),
            4 => (x, 0d, s),
            _ => (s, 0d, x)
        };
        static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return new RgbColor(Byte(r + rest), Byte(g + rest), Byte(b + rest));
    }

    public static (double Hue, double Saturation) ToHue(RgbColor c)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B)), d = max - min;
        if (max == 0 || d == 0) return (0, 0);
        double h = max == c.R ? (c.G - c.B) / d % 6 : max == c.G ? (c.B - c.R) / d + 2 : (c.R - c.G) / d + 4;
        return ((h * 60 + 360) % 360, d / max * 100);
    }
}
