using System.Text.Json.Serialization;

namespace OmniControl.Core.Models;

public enum LightDirection { Right, Left, Down, Up, Out, In }

/// <summary>The lit field of a keyboard in millimetres. Area is the width of one light; 0 when every key has its own.</summary>
public readonly record struct KeyboardSize(double Width, double Height, double Area = 0);

/// <summary>A place in millimetres from the middle of its keyboard. A pattern asks only for this, so it is equally wide on every keyboard.</summary>
public readonly record struct KeyPlace(double X, double Y);

/// <summary>How an effect looks, apart from its speed and brightness. Every effect has its own and all of it can be changed.</summary>
public sealed record LightLook
{
    public const int MostColours = 8, Whole = 0, WidestSize = 20;

    /// <summary>Colours in their order, "#FF0000 #00FF00". Null means the one colour chosen for all effects.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Palette { get; init; }
    /// <summary>Width of one colour or of one band in centimetres; 0 lights the whole device alike.</summary>
    public int Size { get; init; } = 6;
    /// <summary>From 0, one colour melts into the next, to 100, hard edges.</summary>
    public int Sharpness { get; init; } = 50;
    /// <summary>What is left of the light between the bands, in percent.</summary>
    public int Background { get; init; } = 8;
    public LightDirection Direction { get; init; }

    public static string Join(IEnumerable<RgbColor> colours) => string.Join(' ', colours.Take(MostColours).Select(c => c.Hex));

    public static RgbColor[] Split(string? palette, string single)
    {
        var colours = (palette ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(MostColours).Select(RgbColor.FromHex).ToArray();
        return colours.Length > 0 ? colours : new[] { RgbColor.FromHex(single) };
    }

    public static LightLook For(RgbEffectMode mode) => mode switch
    {
        RgbEffectMode.ColorCycle or RgbEffectMode.Wave => new() { Palette = LightPalette.Rainbow, Size = 5, Sharpness = 40 },
        RgbEffectMode.Breathing => new() { Size = Whole, Sharpness = 0, Background = 5 },
        RgbEffectMode.Heartbeat => new() { Size = Whole, Sharpness = 30, Background = 6 },
        RgbEffectMode.Sweep => new() { Size = 7, Sharpness = 60 },
        RgbEffectMode.Pendulum => new() { Size = 7, Sharpness = 65 },
        RgbEffectMode.Ripple => new() { Size = 4, Sharpness = 60, Direction = LightDirection.Out },
        RgbEffectMode.Sparkles => new() { Size = 8, Background = 12 },
        RgbEffectMode.Duet => new() { Palette = "#0050FF #FF0078", Size = 8 },
        RgbEffectMode.Fire => new() { Palette = LightPalette.Fire, Size = 5, Sharpness = 35, Direction = LightDirection.Up },
        RgbEffectMode.Ocean => new() { Palette = LightPalette.Ocean, Size = 7, Sharpness = 40, Background = 35 },
        RgbEffectMode.Aurora => new() { Palette = LightPalette.Aurora, Size = 9, Sharpness = 35 },
        RgbEffectMode.Sunset => new() { Palette = LightPalette.Sunset, Size = 9, Sharpness = 35 },
        _ => new()
    };
}

/// <summary>Ready sets of colours. Each one is at full strength; only the embers of the fire are dark on purpose.</summary>
public sealed record LightPalette(string Name, string Colours)
{
    public const string Rainbow = "#FF0000 #FF6A00 #FFC800 #00FF28 #00FFFF #0050FF #8C00FF #FF0096",
        Fire = "#780000 #FF3200 #FF8200 #FFD228", Ocean = "#0028FF #0096FF #00FFE6", Aurora = "#00FF8C #1496FF #9600FF", Sunset = "#7800FF #FF1464 #FF8200";

    public static IReadOnlyList<LightPalette> All { get; } = new LightPalette[]
    {
        new("Веселка", Rainbow), new("Неон", "#FF0082 #00FFFF #7800FF"), new("Вогонь", Fire), new("Океан", Ocean), new("Сяйво", Aurora),
        new("Захід", Sunset), new("Лід", "#FFFFFF #50B4FF #143CFF"), new("Ліс", "#00961E #14FF28 #C8FF1E"), new("Червоне й біле", "#FF0000 #FFFFFF")
    };
}
