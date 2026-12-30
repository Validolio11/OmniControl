using System.Windows.Input;
using System.Windows.Media;
using OmniControl.App.Views;
using OmniControl.Core.Models;

namespace OmniControl.App.ViewModels;

public sealed record LightSlot(int Number, string Hex, bool IsChosen);
/// <summary>A keyboard for the preview, in its true size.</summary>
public sealed record LightKeyboard(string Name, KeyboardSize Size, IReadOnlyList<KeyLight>? Lamps)
{
    public string SizeText => $"{Size.Width / 10:0.#} × {Size.Height / 10:0.#} см";
    public string Hint => Size.Area > 0
        ? $"{Name}: {Math.Round(Size.Width / Size.Area)} ділянки по {Size.Area / 10:0.#} см, вужчої смуги вона показати не може"
        : $"{Name}: світлодіодів {Lamps?.Count ?? 0}, кожна клавіша має свій колір";
}
public sealed record LightWay(LightDirection Direction, string IconKey, string Name)
{
    public Geometry Icon => Icons.Get(IconKey);
}

/// <summary>The light being chosen on the page. Devices and settings change only when it is applied.</summary>
public sealed class LightDraft : Observable
{
    private static readonly LightKeyboard Usual = new("Клавіатура ноутбука", new KeyboardSize(330, 110, 110), null);
    private readonly Func<AppSettings> _settings;
    private readonly Dictionary<RgbEffectMode, LightSpeed> _speeds = new();
    private readonly Dictionary<RgbEffectMode, LightLook> _looks = new();
    private RgbColor _colour = new(0, 111, 238);
    private double _hue, _saturation;
    private int _brightness = 80, _slot;
    private RgbEffectMode _effect;

    public LightDraft(Func<AppSettings> settings)
    {
        _settings = settings;
        PickEffect = new RelayCommand(p => { if (p is RgbEffectMode mode) Effect = mode; });
        PickColour = new RelayCommand(p => { if (p is string hex) Paint(RgbColor.FromHex(hex), isPicked: true); });
        PickSlot = new RelayCommand(p => { if (p is int slot) Choose(slot); });
        PickPalette = new RelayCommand(p => { if (p is string colours) { _slot = 0; Look = Look with { Palette = colours }; Choose(0); } });
        PickWay = new RelayCommand(p => { if (p is LightDirection way) Look = Look with { Direction = way }; });
        AddColour = new RelayCommand(_ => Add());
        RemoveColour = new RelayCommand(_ => Remove());
        Reset = new RelayCommand(_ => { _slot = 0; _speeds[_effect] = Speed.ChangeTo(LightSpeed.Normal, LightingPattern.Now); Look = LightLook.For(_effect); Choose(0); });
        Load();
    }

    public ICommand PickEffect { get; }
    public ICommand PickColour { get; }
    public ICommand PickSlot { get; }
    public ICommand PickPalette { get; }
    public ICommand PickWay { get; }
    public ICommand AddColour { get; }
    public ICommand RemoveColour { get; }
    public ICommand Reset { get; }

    public IReadOnlyList<LightOption> Effects => LightOption.All;
    public IReadOnlyList<LightPalette> Palettes => LightPalette.All;
    public IReadOnlyList<string> Swatches { get; } = new[] { "#FF2A2A", "#FF6B35", "#F9E24A", "#17C964", "#00D4FF", "#2F6BFF", "#B04CFF", "#FFFFFF" };
    public IReadOnlyList<LightWay> Ways { get; } = new LightWay[]
    {
        new(LightDirection.Right, "IRight", "Праворуч"), new(LightDirection.Left, "ILeft", "Ліворуч"), new(LightDirection.Down, "IDown", "Униз"),
        new(LightDirection.Up, "IUp", "Угору"), new(LightDirection.Out, "IOut", "Від центру"), new(LightDirection.In, "IIn", "До центру")
    };

    private IReadOnlyList<LightKeyboard> _keyboards = new[] { Usual };
    public IReadOnlyList<LightKeyboard> Keyboards { get => _keyboards; set { _keyboards = value.Count > 0 ? value : new[] { Usual }; Changed(); } }

    public void Load()
    {
        var saved = _settings();
        _colour = RgbColor.FromHex(saved.LastRgbHex);
        (_brightness, _effect, _slot) = (Math.Clamp(saved.LastRgbBrightness, 0, 100), LightOption.For(saved.LastRgbEffect).Mode, 0);
        Choose(0);
        Changed("");
    }

    /// <summary>Keeps what is chosen as the look of this effect.</summary>
    public void Save()
    {
        var kept = _settings();
        (kept.LastRgbHex, kept.LastRgbBrightness, kept.LastRgbEffect) = (_colour.Hex, _brightness, _effect);
        if (HasSpeed) kept.LightSpeeds[_effect] = Speed;
        if (State.Look is { } look) kept.LightLooks[_effect] = look; else kept.LightLooks.Remove(_effect);
    }

    public LightState State => new(_colour.Hex, _brightness, _effect) { Speed = Speed, Look = Look == LightLook.For(_effect) ? null : Look };

    public RgbEffectMode Effect
    {
        get => _effect;
        set { if (_effect == value) return; (_effect, _slot) = (value, 0); Choose(0); Changed(""); }
    }
    public string EffectName => LightOption.For(_effect).Name;
    public int Brightness { get => _brightness; set { _brightness = Math.Clamp(value, 0, 100); Changed(); Changed(nameof(State)); } }
    public bool IsOff => _effect == RgbEffectMode.Off;
    public bool IsSoftwareEffect => LightingPattern.IsSoftware(_effect);

    // ===== Colours =====

    private LightLook Look
    {
        get => _looks.GetValueOrDefault(_effect) ?? _settings().LightLooks.GetValueOrDefault(_effect) ?? LightLook.For(_effect);
        set { _looks[_effect] = value; Changed(""); }
    }
    private RgbColor[] Colours => LightLook.Split(Look.Palette, _colour.Hex);
    /// <summary>A flow needs something to flow into.</summary>
    private int Fewest => LightingPattern.UsesColor(_effect) ? 1 : 2;

    public IReadOnlyList<LightSlot> Slots => IsOff ? Array.Empty<LightSlot>() : Colours.Select((c, i) => new LightSlot(i, c.Hex, i == _slot)).ToArray();
    public bool CanAdd => !IsOff && Colours.Length < LightLook.MostColours;
    public bool CanRemove => !IsOff && Colours.Length > Fewest;

    // Hue and saturation are kept apart from the colour, so white and grey do not lose the hue.
    public double Hue { get => _hue; set => Mix(value, _saturation); }
    public double Saturation { get => _saturation; set => Mix(_hue, value); }
    public System.Windows.Media.Color HueColour { get { var c = ColorMath.FromHue(_hue, 100); return System.Windows.Media.Color.FromRgb(c.R, c.G, c.B); } }

    private void Mix(double hue, double saturation)
    {
        (_hue, _saturation) = (Math.Clamp(hue, 0, 360), Math.Clamp(saturation, 0, 100));
        Paint(ColorMath.FromHue(_hue, _saturation), isPicked: false);
    }

    private void Choose(int slot)
    {
        var colours = Colours;
        _slot = Math.Clamp(slot, 0, colours.Length - 1);
        Follow(colours[_slot]);
        ShowColours();
    }

    private void Follow(RgbColor c)
    {
        var (hue, saturation) = ColorMath.ToHue(c);
        (_hue, _saturation) = (saturation > 0 ? hue : _hue, saturation);
    }

    private void Paint(RgbColor c, bool isPicked)
    {
        // Choosing a colour is also a wish to see it.
        if (IsOff) Effect = RgbEffectMode.Static;
        if (isPicked) Follow(c);
        if (Look.Palette == null) _colour = c;
        else { var colours = Colours; colours[_slot] = c; _looks[_effect] = Look with { Palette = LightLook.Join(colours) }; }
        ShowColours();
    }

    private void Add()
    {
        if (!CanAdd) return;
        var colours = Colours.ToList();
        colours.Insert(_slot + 1, ColorMath.FromHue((_hue + 80) % 360, Math.Max(_saturation, 85)));
        _looks[_effect] = Look with { Palette = LightLook.Join(colours) };
        Choose(_slot + 1);
    }

    private void Remove()
    {
        if (!CanRemove) return;
        var colours = Colours.ToList();
        colours.RemoveAt(_slot);
        // One colour left is the common one again.
        if (colours.Count == 1) _colour = colours[0];
        _looks[_effect] = Look with { Palette = colours.Count == 1 ? null : LightLook.Join(colours) };
        Choose(Math.Max(0, _slot - 1));
    }

    private void ShowColours()
    {
        foreach (var name in new[] { nameof(Hue), nameof(Saturation), nameof(HueColour), nameof(Slots), nameof(CanAdd), nameof(CanRemove), nameof(State),
            nameof(HasSize), nameof(HasSharpness), nameof(HasWay) }) Changed(name);
    }

    // ===== Shape and motion =====

    private bool IsPlain => IsOff || _effect == RgbEffectMode.Static && Colours.Length == 1;
    public bool HasSize => !IsPlain && LightingPattern.HasPlaces(_effect);
    public bool HasSharpness => !IsPlain && _effect != RgbEffectMode.Sparkles;
    public bool HasBackground => LightingPattern.HasBackground(_effect);
    public bool HasWay => HasSize && _effect != RgbEffectMode.Sparkles;
    public bool HasSpeed => LightingPattern.IsAnimated(_effect);

    public int SmallestSize => _effect is RgbEffectMode.Sparkles or RgbEffectMode.Pendulum ? 1 : LightLook.Whole;
    public int WidestSize => LightLook.WidestSize;
    public int Size { get => Look.Size; set { if (value != Size) Look = Look with { Size = Math.Clamp(value, SmallestSize, WidestSize) }; } }
    public string SizeName => _effect == RgbEffectMode.Sparkles ? "Густота" : "Ширина";
    public string SizeText => _effect == RgbEffectMode.Sparkles ? $"{Size * 5}%" : Size == LightLook.Whole ? "суцільно" : $"{Size} см";
    public int Sharpness { get => Look.Sharpness; set { if (value != Sharpness) Look = Look with { Sharpness = Math.Clamp(value, 0, 100) }; } }
    public int Background { get => Look.Background; set { if (value != Background) Look = Look with { Background = Math.Clamp(value, 0, 100) }; } }
    public LightDirection Way => Look.Direction;

    public LightSpeed Speed => HasSpeed ? _speeds.GetValueOrDefault(_effect, _settings().LightSpeeds.GetValueOrDefault(_effect)) : default;
    public int Pace
    {
        get => Speed.Percent;
        set
        {
            if (!HasSpeed || value == Pace) return;
            _speeds[_effect] = Speed.ChangeTo(value, LightingPattern.Now);
            Changed(); Changed(nameof(PaceText)); Changed(nameof(State));
        }
    }
    public string PaceText => HasSpeed ? LightOption.FormatSpeed(Speed) : "—";
}
