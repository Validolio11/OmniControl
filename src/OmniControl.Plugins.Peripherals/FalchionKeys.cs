namespace OmniControl.Plugins.Peripherals;

/// <summary>A key where it stands: row from the top, left edge and width counted in ordinary keys. Fn has no code and cannot be changed.</summary>
public sealed record RogKey(string Name, int Code, int Row, double X, double Width);

/// <summary>What a key can do. Short is what fits on a key.</summary>
public sealed record KeyAction(string Name, string Short, int Code);

public sealed record KeyActionGroup(string Name, IReadOnlyList<KeyAction> Actions);

/// <summary>Keys of a ROG Falchion RX Low Profile and the numbers it uses for them.</summary>
public static class FalchionKeys
{
    public const int Rows = 5;
    public const double Columns = 16;

    private static readonly Dictionary<string, int> Codes = new()
    {
        ["A"] = 0x1F, ["B"] = 0x32, ["C"] = 0x30, ["D"] = 0x21, ["E"] = 0x13, ["F"] = 0x22, ["G"] = 0x23, ["H"] = 0x24, ["I"] = 0x18,
        ["J"] = 0x25, ["K"] = 0x26, ["L"] = 0x27, ["M"] = 0x34, ["N"] = 0x33, ["O"] = 0x19, ["P"] = 0x1A, ["Q"] = 0x11, ["R"] = 0x14,
        ["S"] = 0x20, ["T"] = 0x15, ["U"] = 0x17, ["V"] = 0x31, ["W"] = 0x12, ["X"] = 0x2F, ["Y"] = 0x16, ["Z"] = 0x2E,
        ["1"] = 0x02, ["2"] = 0x03, ["3"] = 0x04, ["4"] = 0x05, ["5"] = 0x06, ["6"] = 0x07, ["7"] = 0x08, ["8"] = 0x09, ["9"] = 0x0A, ["0"] = 0x0B,
        ["`"] = 0x01, ["-"] = 0x0C, ["="] = 0x0D, ["["] = 0x1B, ["]"] = 0x1C, ["\\"] = 0x1D, [";"] = 0x28, ["'"] = 0x29, [","] = 0x35, ["."] = 0x36, ["/"] = 0x37,
        ["Esc"] = 0x6E, ["Tab"] = 0x10, ["Caps"] = 0x1E, ["Enter"] = 0x2B, ["Bksp"] = 0x0F, ["Space"] = 0x3D,
        ["Shift"] = 0x2C, ["Ctrl"] = 0x3A, ["Alt"] = 0x3C, ["Win"] = 0x3B, ["Menu"] = 0x41, ["R Shift"] = 0x39, ["R Ctrl"] = 0x40, ["R Alt"] = 0x3E,
        ["Ins"] = 0x4B, ["Del"] = 0x4C, ["Home"] = 0x50, ["End"] = 0x51, ["PgUp"] = 0x55, ["PgDn"] = 0x56,
        ["↑"] = 0x53, ["↓"] = 0x54, ["←"] = 0x4F, ["→"] = 0x59, ["PrtSc"] = 0x7C, ["ScrLk"] = 0x7D, ["Pause"] = 0x7E,
        ["F1"] = 0x70, ["F2"] = 0x71, ["F3"] = 0x72, ["F4"] = 0x73, ["F5"] = 0x74, ["F6"] = 0x75, ["F7"] = 0x76, ["F8"] = 0x77, ["F9"] = 0x78,
        ["F10"] = 0x79, ["F11"] = 0x7A, ["F12"] = 0x7B
    };

    public static IReadOnlyList<RogKey> Keys { get; } = new[]
    {
        "Esc 1 2 3 4 5 6 7 8 9 0 - = Bksp:2 Ins",
        "Tab:1.5 Q W E R T Y U I O P [ ] \\:1.5 Del",
        "Caps:1.75 A S D F G H J K L ; ' Enter:2.25 PgUp",
        "Shift:2.25 Z X C V B N M , . / R_Shift:1.75 ↑ PgDn",
        "Ctrl:1.25 Win:1.25 Alt:1.25 Space:6.25 R_Alt Fn R_Ctrl ← ↓ →"
    }.SelectMany(Row).ToArray();

    public static IReadOnlyList<KeyActionGroup> Groups { get; } = new KeyActionGroup[]
    {
        new("Медіа", new KeyAction[]
        {
            new("Гучніше", "Гучн +", 0xBB), new("Тихіше", "Гучн −", 0xBC), new("Без звуку", "Тиша", 0xB8), new("Грати або пауза", "Пауза", 0xB7),
            new("Наступна", "Далі", 0xB5), new("Попередня", "Назад", 0xB4), new("Зупинити", "Стоп", 0xB6)
        }),
        new("F1–F12", Plain(Enumerable.Range(1, 12).Select(n => $"F{n}"))),
        new("Керування", Plain("Esc Tab Caps Enter Bksp Space Shift Ctrl Alt Win Menu R_Shift R_Ctrl R_Alt Ins Del Home End PgUp PgDn ↑ ↓ ← → PrtSc ScrLk Pause".Split(' '))),
        new("Символи", Plain("Q W E R T Y U I O P A S D F G H J K L Z X C V B N M 1 2 3 4 5 6 7 8 9 0 ` - = [ ] \\ ; ' , . /".Split(' '))),
        new("Миша", new KeyAction[]
        {
            new("Ліва кнопка", "ЛКМ", 0x01F0), new("Права кнопка", "ПКМ", 0x01F1), new("Середня кнопка", "СКМ", 0x01F2),
            new("Коліщатко вгору", "Кол ↑", 0x01E8), new("Коліщатко вниз", "Кол ↓", 0x01E9)
        })
    };

    public static KeyAction? ActionOf(int code) => Groups.SelectMany(g => g.Actions).FirstOrDefault(a => a.Code == code);

    private static IEnumerable<RogKey> Row(string text, int row)
    {
        double x = 0;
        foreach (var part in text.Split(' '))
        {
            var (name, width) = part.Split(':') is { Length: 2 } two && two[0].Length > 0
                ? (two[0].Replace('_', ' '), double.Parse(two[1], System.Globalization.CultureInfo.InvariantCulture)) : (part.Replace('_', ' '), 1);
            yield return new RogKey(name, Codes.GetValueOrDefault(name), row, x, width);
            x += width;
        }
    }

    private static KeyAction[] Plain(IEnumerable<string> names) => names.Select(n => n.Replace('_', ' ')).Select(n => new KeyAction(n, n, Codes[n])).ToArray();
}
