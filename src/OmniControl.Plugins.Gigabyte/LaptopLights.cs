using HidSharp;
using OmniControl.Core.Models;
using OmniControl.Core.Plugins;

namespace OmniControl.Plugins.Gigabyte;

/// <summary>
/// The lights of the laptop over USB, without administrator rights and without Gigabyte Control Center.
/// Finds the controllers and keeps the back independent of the keyboard.
/// </summary>
public sealed class LaptopLights : IDisposable
{
    private const int Vendor = 0x0414, BackOf16X = 0x8012, OutputLength = 65;
    private const uint LightUsage = 0xFF010001;
    private static readonly HashSet<int> ZonedKeyboards = new() { 0x8005, 0x8009, 0x8101 };
    private static readonly HashSet<int> Keyboards = new(ZonedKeyboards) { 0x7A3F, 0x7A43 };
    private static readonly HashSet<int> Backs = new() { BackOf16X, 0x7A42, 0x7A44 };

    /// <summary>One change at a time: a keyboard effect and the light of the back depend on each other.</summary>
    private readonly object _gate = new();
    private (string Path, LaptopLight Light)? _keyboard, _back;
    private (RgbColor Color, int Percent, RgbEffectMode Mode)? _backWish;

    public LaptopLights() { }

    /// <summary>For tests: lights that need no USB.</summary>
    public LaptopLights(LaptopLight? keyboard, LaptopLight? back)
    {
        if (keyboard != null) _keyboard = ("", keyboard);
        if (back != null) _back = ("", back);
    }

    public bool HasKeyboard => _keyboard != null;
    public bool HasZonedKeyboard => _keyboard?.Light is ZonedKeyboard;
    public bool HasBack => _back != null;
    public bool HasDevices => HasKeyboard || HasBack;
    private bool _enabled = true;
    internal bool IsEnabled
    {
        get => _enabled;
        set
        {
            lock (_gate)
            {
                _enabled = value;
                if (!value && _keyboard?.Light is ZonedKeyboard keyboard) keyboard.StopAnimation();
            }
        }
    }
    public string LastError => string.Join(", ", new[] { _keyboard, _back }.Select(l => l?.Light.LastError).Where(e => !string.IsNullOrEmpty(e)));

    public void Refresh()
    {
        lock (_gate)
        {
            var found = DeviceList.Local.GetHidDevices(Vendor).Where(IsLight).ToList();
            var keyboard = found.Find(d => Keyboards.Contains(d.ProductID));
            var back = found.Find(d => Backs.Contains(d.ProductID));
            // Newer models with the same interface under a number not known yet.
            foreach (var other in found.Where(d => !Keyboards.Contains(d.ProductID) && !Backs.Contains(d.ProductID)))
                if (keyboard == null) keyboard = other;
                else back ??= other;
            Take(ref _keyboard, keyboard);
            Take(ref _back, back);
        }
    }

    public bool ApplyKeyboard(RgbColor color, int percent, RgbEffectMode mode)
        => ApplyKeyboard(color, percent, mode, default);

    public bool ApplyKeyboard(RgbColor color, int percent, RgbEffectMode mode, LightSpeed speed)
        => ApplyKeyboard(new LightState(color.Hex, percent, mode) { Speed = speed });

    public bool ApplyKeyboard(LightState state)
    {
        var (color, percent, mode) = (RgbColor.FromHex(state.Hex), state.Brightness, state.Effect);
        lock (_gate)
        {
            if (!IsEnabled) return false;
            if (!HasKeyboard) Refresh();
            if (_keyboard is not { } keyboard) return false;
            if (LightingPattern.IsSoftware(mode) && keyboard.Light is not ZonedKeyboard) return false;
            bool ok = keyboard.Light is ZonedKeyboard zones
                ? zones.Apply(state)
                : keyboard.Light.Apply(color, percent, mode);
            // All animated modes on a zoned keyboard now use independent colours.
            TellBack(keyboard.Light is ZonedKeyboard ? RgbEffectMode.Static : mode);
            // The back has copied an effect of the keyboard; give it its own light again.
            bool isMoved = keyboard.Light is not ZonedKeyboard { HasMovedBack: false };
            bool backRestored = !isMoved || _backWish is not var (c, p, m) || ApplyBack(c, p, m);
            if (keyboard.Light is ZonedKeyboard zoned && backRestored) zoned.HasMovedBack = false;
            return ok;
        }
    }

    public bool ApplyBack(RgbColor color, int percent, RgbEffectMode mode)
    {
        // The back must never receive a stream of software frames.
        if (LightingPattern.IsSoftware(mode)) return false;
        lock (_gate)
        {
            if (!IsEnabled) return false;
            if (!HasBack) Refresh();
            if (_back is not { } back) return false;
            _backWish = (color, percent, mode);
            return back.Light.Apply(color, percent, mode);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _enabled = false;
            _keyboard?.Light.Dispose();
            _back?.Light.Dispose();
            _keyboard = null;
            _back = null;
        }
    }

    private void TellBack(RgbEffectMode keyboardMode)
    {
        if (_back?.Light is BackLight back) back.Copied = ZonedKeyboard.LeavesBackFree(keyboardMode) ? null : keyboardMode;
    }

    /// <summary>A controller that is still there keeps its object, and with it the pace of its commands.</summary>
    private static void Take(ref (string Path, LaptopLight Light)? place, HidDevice? device)
    {
        if (place?.Path == device?.DevicePath) return;
        place?.Light.Dispose();
        place = device == null ? null : (device.DevicePath, Create(device));
    }

    private static LaptopLight Create(HidDevice device)
    {
        var controller = new LightController(() => device.TryOpen(out var stream) ? new HidPipe(stream) : null);
        return ZonedKeyboards.Contains(device.ProductID) ? new ZonedKeyboard(controller)
            : device.ProductID == BackOf16X ? new BackLight(controller)
            : new OlderLight(controller);
    }

    private static bool IsLight(HidDevice device)
    {
        try
        {
            return device.GetMaxFeatureReportLength() == LightProtocol.ReportLength && device.GetMaxOutputReportLength() == OutputLength
                && device.GetReportDescriptor().DeviceItems.Any(i => i.Usages.ContainsValue(LightUsage));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return false; }
    }

    private sealed class HidPipe(HidStream stream) : ILightPipe
    {
        public void Write(byte[] report) => stream.SetFeature(report);

        public byte[] Read()
        {
            var reply = new byte[LightProtocol.ReportLength];
            stream.GetFeature(reply);
            return reply;
        }

        public void Dispose() => stream.Dispose();
    }
}
