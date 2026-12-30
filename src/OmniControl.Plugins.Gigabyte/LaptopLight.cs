using OmniControl.Core.Models;
using OmniControl.Core.Plugins;

namespace OmniControl.Plugins.Gigabyte;

/// <summary>One light of the laptop. True means the controller has confirmed the change, where it can.</summary>
public abstract class LaptopLight(LightController controller) : IDisposable
{
    protected LightController Controller { get; } = controller;
    public string LastError => Controller.LastError;

    public abstract bool Apply(RgbColor color, int percent, RgbEffectMode mode);
    public virtual void Dispose() => Controller.Dispose();

    protected byte[]? Try(byte area, byte[] effect) => Controller.Send(effect) ? Controller.Ask(LightProtocol.Question(area)) : null;
}

/// <summary>Models that report nothing back.</summary>
public sealed class OlderLight(LightController controller) : LaptopLight(controller)
{
    public override bool Apply(RgbColor color, int percent, RgbEffectMode mode) => Controller.Send(LightProtocol.Older(color, percent, mode));
}

/// <summary>A keyboard with three lit areas. It listens at addresses of its own and ignores the usual one without an error.</summary>
public sealed class ZonedKeyboard(LightController controller) : LaptopLight(controller)
{
    private const byte EffectArea = 2;
    private static readonly byte[] Zones = { 3, 4, 5 };

    private readonly object _gate = new();
    private Show? _animation;

    /// <summary>While the areas have colours of their own, the back of the laptop is free to have its own as well.</summary>
    public static bool LeavesBackFree(RgbEffectMode mode) => mode != RgbEffectMode.Breathing;

    /// <summary>The lit field, and the middles of the three areas from its middle.</summary>
    public static readonly KeyboardSize Size = new(330, 110, 110);
    public static readonly double[] Places = { -110, 0, 110 };

    public override bool Apply(RgbColor color, int percent, RgbEffectMode mode) => Apply(new LightState(color.Hex, percent, mode));

    internal bool Apply(LightState state)
    {
        lock (_gate)
        {
            state = state with { Brightness = Math.Clamp(state.Brightness, 0, 100), Effect = state.Brightness <= 0 ? RgbEffectMode.Off : state.Effect };
            if (_animation is { IsRunning: true } running && running.State == state) return true;
            StopAnimation();
            var brush = new LightBrush(state, Size.Area);
            var wanted = Colours(brush, LightingPattern.Now);
            if (LightingPattern.IsAnimated(state.Effect))
            {
                if (!Prepare(state.Hex, wanted)) return false;
                _animation = new Show(this, state, brush);
                return true;
            }
            // Dark is black areas: with an "off" effect the areas would flash, and the back of the laptop would go dark as well.
            return Prepare(state.Hex, wanted) && Zones.Select((zone, n) => Controller.Send(LightProtocol.ZoneColour(zone, wanted[n], LightProtocol.MaxLevel))).ToArray().All(ok => ok)
                && Zones.Select((zone, n) => LightProtocol.HasColour(Controller.Ask(LightProtocol.Question(zone)), wanted[n])).All(ok => ok);
        }
    }

    private static RgbColor[] Colours(LightBrush brush, double now) => Places.Select(x => brush.At(now, x, 0).ForLamps()).ToArray();

    /// <summary>An effect was sent, and the back of the laptop has copied it. Whoever reads this gives the back its light again.</summary>
    public bool HasMovedBack { get; set; }

    /// <summary>
    /// Makes the areas ready for colours. They stay ready, at full level: the brightness is in the colours.
    /// So on, off and every new colour need no effect in between, which would be seen as a flash.
    /// </summary>
    private bool Prepare(string hex, IReadOnlyList<RgbColor> colours)
    {
        if (LightProtocol.IsReadyForColours(Controller.Ask(LightProtocol.Question(EffectArea)), LightProtocol.MaxLevel)) return true;
        HasMovedBack = true;
        // Until the areas are painted the back copies the keyboard, so that is done at once, and with the brightness that is wanted.
        // The effect itself gets the plain colour: a dark one would be taken for white, the last of its seven.
        return Start(RgbColor.FromHex(hex), 100, RgbEffectMode.Static)
            && Zones.Select((zone, n) => (zone, n)).All(z => Controller.Send(LightProtocol.ZoneColour(z.zone, colours[z.n], LightProtocol.MaxLevel)));
    }

    private bool Start(RgbColor color, int percent, RgbEffectMode mode)
    {
        var effect = LightProtocol.Effect(EffectArea, color, percent, mode);
        return LightProtocol.IsKept(effect, Try(EffectArea, effect));
    }

    internal void StopAnimation()
    {
        lock (_gate)
        {
            _animation?.Dispose();
            _animation = null;
        }
    }

    public override void Dispose()
    {
        StopAnimation();
        base.Dispose();
    }

    /// <summary>The first step of an LED of this keyboard is a big one, and it is seen as a blink. So in motion none goes out beside a lit one.</summary>
    private static RgbColor Soften(RgbColor c)
    {
        byte least = (byte)(Math.Max(c.R, Math.Max(c.G, c.B)) * 0.03);
        return new(Math.Max(c.R, least), Math.Max(c.G, least), Math.Max(c.B, least));
    }

    private sealed class Painter(LightController controller)
    {
        private readonly RgbColor?[] _shown = new RgbColor?[Zones.Length];

        /// <summary>The keyboard may show something else now, so every area is sent again.</summary>
        public void Forget() => Array.Clear(_shown);

        public bool Paint(IReadOnlyList<RgbColor> colours)
        {
            for (int i = 0; i < _shown.Length; i++)
            {
                if (_shown[i] == colours[i]) continue;
                if (!controller.Send(LightProtocol.ZoneColour(Zones[i], colours[i], LightProtocol.MaxLevel))) return false;
                _shown[i] = colours[i];
            }
            return true;
        }
    }

    /// <summary>One painter for all three areas. LightController still paces every write.</summary>
    private sealed class Show : IDisposable
    {
        private static readonly TimeSpan Retry = TimeSpan.FromSeconds(5);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _task;

        private readonly LightBrush _brush;
        public LightState State { get; }
        public bool IsRunning => !_task.IsCompleted;

        public Show(ZonedKeyboard keyboard, LightState state, LightBrush brush)
        {
            (State, _brush) = (state, brush);
            _task = Task.Run(() => Run(keyboard));
        }

        private void Run(ZonedKeyboard keyboard)
        {
            var stop = _stop.Token;
            var painter = new Painter(keyboard.Controller);
            long last = Environment.TickCount64;
            while (!stop.IsCancellationRequested)
            {
                // After a long gap the computer has slept, and the keyboard may have forgotten its state.
                bool isLost = Environment.TickCount64 - last > Retry.TotalMilliseconds;
                var colours = Colours(_brush, LightingPattern.Now).Select(Soften).ToArray();
                if (isLost) painter.Forget();
                bool ok = (!isLost || keyboard.Prepare(State.Hex, colours)) && painter.Paint(colours);
                if (ok) last = Environment.TickCount64;
                stop.WaitHandle.WaitOne(ok ? TimeSpan.FromMilliseconds(32) : Retry);
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            if (_task.Wait(TimeSpan.FromSeconds(2))) _stop.Dispose();
        }
    }
}

/// <summary>
/// The back of an AORUS 16X: two strips and the projected logo, always lit alike.
/// Its rainbow runs in the controller and is never streamed from here, see <see cref="LightController"/>.
/// </summary>
public sealed class BackLight(LightController controller) : LaptopLight(controller)
{
    private const byte Area = 0;
    /// <summary>Firmware 0.1.5. Older ones send an exact colour to the left strip alone, so there one of the seven colours is used.</summary>
    private const int LightsAllParts = 15;
    private bool? _takesAnyColour;

    /// <summary>The keyboard runs an effect of the controller, which the back can only copy.</summary>
    public RgbEffectMode? Copied { get; set; }

    public override bool Apply(RgbColor color, int percent, RgbEffectMode mode)
    {
        if (percent <= 0) mode = RgbEffectMode.Off;
        if (mode == RgbEffectMode.Static && TakesAnyColour())
        {
            var exact = LightProtocol.ExactColour(color, percent);
            return LightProtocol.IsExactKept(exact, Try(Area, exact)) || LightProtocol.IsExactKept(exact, Try(Area, exact));
        }
        var effect = mode is RgbEffectMode.ColorCycle or RgbEffectMode.Wave ? LightProtocol.CycleTogether(percent) : LightProtocol.Effect(Area, color, percent, mode);
        // The first command after a copied effect is sometimes lost.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var reply = Try(Area, effect);
            if (LightProtocol.IsKept(effect, reply)) return true;
            // A copy is right when both should look the same.
            if (LightProtocol.IsFollowing(reply) && mode == Copied) return true;
        }
        return false;
    }

    private bool TakesAnyColour()
    {
        if (_takesAnyColour is { } known) return known;
        if (LightProtocol.Version(Controller.Ask(LightProtocol.VersionQuestion)) is not { } version) return false;
        _takesAnyColour = version >= LightsAllParts;
        return _takesAnyColour.Value;
    }
}
