namespace OmniControl.Core.Models;

public static class LampColour
{
    /// <summary>
    /// A colour of the screen as an LED has to be told it. A screen shows 20 of 255 as almost nothing, an LED as a clear glow,
    /// so a red with a trace of green and blue came out pink. The strongest channel stays as it is: nothing gets darker.
    /// </summary>
    public static RgbColor ForLamps(this RgbColor c)
    {
        double most = Math.Max(c.R, Math.Max(c.G, c.B));
        if (most == 0) return c;
        byte Lamp(byte v) => (byte)Math.Round(most * Math.Pow(v / most, 2.2));
        return new(Lamp(c.R), Lamp(c.G), Lamp(c.B));
    }
}
