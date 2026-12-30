namespace OmniControl.App.ViewModels;

/// <summary>Decides when a low charge is worth a message: once at 20% and once at 10%, until the device is charged again.</summary>
public sealed class ChargeWatch
{
    public const int Low = 20, Critical = 10;
    private const int Charged = 30;
    private readonly Dictionary<string, int> _told = new();

    public bool ShouldTell(string device, int percent, bool isCharging = false)
    {
        int told = _told.GetValueOrDefault(device), now = percent <= Critical ? 2 : percent <= Low ? 1 : 0;
        // The reading jumps up and down by a few percent, so only a clear rise starts over.
        if (isCharging || percent >= Charged) { _told.Remove(device); return false; }
        if (now <= told) return false;
        _told[device] = now;
        return true;
    }
}
