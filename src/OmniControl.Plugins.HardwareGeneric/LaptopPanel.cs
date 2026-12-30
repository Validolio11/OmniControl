namespace OmniControl.Plugins.HardwareGeneric;

/// <summary>The rate of the laptop's own screen. Apart, so that tests change no real one.</summary>
public interface ILaptopPanel
{
    int? Hertz { get; }
    bool? IsOnNvidia { get; }
    bool Set(int hertz);
}

public sealed class LaptopPanel : ILaptopPanel
{
    public int? Hertz => LongBattery.Hertz();
    public bool? IsOnNvidia => LongBattery.IsPanelOnNvidia();
    public bool Set(int hertz) => LongBattery.SetHertz(hertz);
}
