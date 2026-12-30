using OmniControl.Core.Models;

namespace OmniControl.Core.Services;

/// <summary>What the laptop does now: percent of work and degrees. Null is not known.</summary>
public readonly record struct Situation(double? Processor, double? Card, double? Heat);

/// <summary>Why the automatic choice is what it is.</summary>
public enum AutoReason { Usual, Calm, Card, Heat, Struggle, Waiting }

/// <summary>
/// Chooses the profile from what the laptop does. More air comes within seconds, less only after two quiet minutes: a loading
/// screen or a pause in a game must not be heard. A program that opens and is done in a moment changes nothing.
/// </summary>
public sealed class AutoPilot
{
    /// <summary>Less air only after so long.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(2);
    /// <summary>The gaming profile gets this long to cool before everything is turned on.</summary>
    public static readonly TimeSpan Trial = TimeSpan.FromMinutes(1);

    // Measured on an AORUS 16X: a desktop with two monitors 1 to 2, light drawing up to 19, the card at full work 61 to 66.
    private const double CardWorks = 30, CardRests = 12;
    // A processor alone at full work stands at 95 degrees for 8 to 14 seconds and then at 72 to 76: the balance is enough for that.
    private const double Hot = 82, Cooled = 72, TooHot = 86, Eased = 78;

    private readonly Smooth _processor = new(12), _card = new(12), _heat = new(30);
    private PerformanceProfile? _profile;
    private TimeSpan _held, _calm, _rest;

    public AutoReason Reason { get; private set; }

    /// <summary>What was seen before says nothing about now: after a sleep, or when the user has just turned this on.</summary>
    public void Forget()
    {
        foreach (var value in new[] { _processor, _card, _heat }) value.Forget();
        (_profile, _held, _calm, _rest, Reason) = (null, default, default, default, AutoReason.Usual);
    }

    /// <summary>The laptop refused. It is left alone for a minute and only then asked again.</summary>
    public void Rest() => _rest = TimeSpan.FromMinutes(1);

    /// <param name="now">The profile that is on, whoever chose it.</param>
    public PerformanceProfile Follow(PerformanceProfile now, Situation seen, TimeSpan passed)
    {
        if (_profile != now) (_profile, _held, _calm) = (now, default, default);
        _held += passed;
        _processor.Add(seen.Processor, passed);
        _card.Add(seen.Card, passed);
        _heat.Add(seen.Heat, passed);

        if (_rest > TimeSpan.Zero) { _rest -= passed; return now; }
        var (wanted, reason) = Want(now);
        if (wanted >= now)
        {
            _calm = default;
            Reason = reason;
            return wanted;
        }
        _calm += passed;
        Reason = AutoReason.Waiting;
        // One step at a time, each of them after its own quiet minutes.
        return _calm >= Patience ? now - 1 : now;
    }

    /// <summary>To stay takes less than to come, or the profile would swing around one number.</summary>
    private (PerformanceProfile, AutoReason) Want(PerformanceProfile now)
    {
        double card = _card.Value ?? 0, heat = _heat.Value ?? 0;
        bool isGame = now >= PerformanceProfile.Performance, isMost = now == PerformanceProfile.Turbo, isQuiet = now == PerformanceProfile.Silent;
        if (isMost ? heat >= Eased : now == PerformanceProfile.Performance && _held >= Trial && heat >= TooHot) return (PerformanceProfile.Turbo, AutoReason.Struggle);
        if (card >= (isGame ? CardRests : CardWorks)) return (PerformanceProfile.Performance, AutoReason.Card);
        if (heat >= (isGame ? Cooled : Hot)) return (PerformanceProfile.Performance, AutoReason.Heat);
        if (_processor.Value is double work && work < (isQuiet ? 25 : 12) && card < CardRests && heat < (isQuiet ? 72 : 64)) return (PerformanceProfile.Silent, AutoReason.Calm);
        return (PerformanceProfile.Balanced, AutoReason.Usual);
    }

    /// <summary>An average in which old readings fade. A reading that is missing changes nothing.</summary>
    private sealed class Smooth(double seconds)
    {
        public double? Value { get; private set; }
        public void Forget() => Value = null;
        public void Add(double? next, TimeSpan passed)
        {
            if (next is not double n || !double.IsFinite(n)) return;
            Value = Value is double v ? v + (n - v) * (1 - Math.Exp(-passed.TotalSeconds / seconds)) : n;
        }
    }
}
