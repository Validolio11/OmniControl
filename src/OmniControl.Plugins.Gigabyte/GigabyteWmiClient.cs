using System.Management;
using System.Runtime.CompilerServices;

namespace OmniControl.Plugins.Gigabyte;

/// <summary>
/// Direct WMI ACPI bridge to Gigabyte / AORUS EC (root\WMI: GB_WMIACPI_Get / GB_WMIACPI_Set).
/// Replaces Gigabyte Control Center (GCC) without background bloatware.
/// </summary>
public sealed class GigabyteWmiClient : ILaptopBus
{
    private const string WmiNamespace = @"root\WMI";
    private const string GetClassName = "GB_WMIACPI_Get";
    private const string SetClassName = "GB_WMIACPI_Set";

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Timer _settled;
    public BiosGuard Guard { get; }

    public GigabyteWmiClient()
    {
        Guard = new BiosGuard(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OmniControl", "bios-guard.json"));
        // The power may go a moment after the command has returned.
        _settled = new Timer(_ => Guard.Survived());
    }
    private ManagementObject? _getInstance;
    private ManagementObject? _setInstance;

    public bool IsHardwarePresent { get; private set; }
    public bool IsConnected => _getInstance != null && _setInstance != null;
    public string LastError { get; private set; } = string.Empty;

    public bool ProbeAndConnect()
    {
        try
        {
            // Check class existence first (works even without elevation)
            using var classCheck = new ManagementClass(WmiNamespace, GetClassName, null);
            _ = classCheck.Methods.Count;
            IsHardwarePresent = true;
        }
        catch (Exception ex)
        {
            IsHardwarePresent = false;
            LastError = $"GB_WMIACPI не знайдено: {ex.Message}";
            return false;
        }

        try
        {
            (var oldGet, var oldSet) = (_getInstance, _setInstance);
            (_getInstance, _setInstance) = (null, null);
            oldGet?.Dispose();
            oldSet?.Dispose();

            var get = GetFirstInstance(GetClassName);
            var set = get != null ? GetFirstInstance(SetClassName) : null;
            if (get != null && set != null)
            {
                (_getInstance, _setInstance) = (get, set);
                LastError = string.Empty;
                return true;
            }
            get?.Dispose();
            set?.Dispose();

            LastError = "Екземпляр GB_WMIACPI недоступний.";
            return false;
        }
        catch (ManagementException mex) when (mex.ErrorCode == ManagementStatus.AccessDenied)
        {
            LastError = "Потрібні права адміністратора для доступу до Gigabyte WMI ACPI.";
            return false;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    private static ManagementObject? GetFirstInstance(string className)
    {
        using var searcher = new ManagementObjectSearcher(WmiNamespace, $"SELECT * FROM {className}");
        using var results = searcher.Get();
        foreach (ManagementObject obj in results)
        {
            return obj;
        }
        return null;
    }

    /// <summary>
    /// Waits for the turn and goes on in the background. WMI only has blocking calls, and thirty of them in a row, when a fan curve
    /// is written, held the window still.
    /// </summary>
    private ConfiguredTaskAwaitable AwayFromWindowAsync(CancellationToken ct) => _lock.WaitAsync(ct).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

    public async Task<int?> GetScalarAsync(string methodName, CancellationToken ct = default)
    {
        if (_getInstance == null) return null;
        await AwayFromWindowAsync(ct);
        try
        {
            if (_getInstance is not { } laptop) return null;
            using var outParams = laptop.InvokeMethod(methodName, null, null);
            if (outParams == null) return null;

            foreach (PropertyData prop in outParams.Properties)
            {
                if (prop.Name.Equals("Data", StringComparison.OrdinalIgnoreCase) ||
                    prop.Name.Equals("Status", StringComparison.OrdinalIgnoreCase))
                {
                    if (prop.Value != null)
                        return Convert.ToInt32(prop.Value);
                }
            }
            return null;
        }
        catch (Exception ex)
        {
            LastError = $"{methodName}: {ex.Message}";
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>One step of the fan curve, as the laptop keeps it.</summary>
    public async Task<(byte Temperature, byte Speed)?> GetFanStepAsync(byte index, CancellationToken ct = default)
    {
        if (_getInstance == null) return null;
        await AwayFromWindowAsync(ct);
        try
        {
            if (_getInstance is not { } laptop) return null;
            using var inParams = laptop.GetMethodParameters("GetFanIndexValue");
            inParams["Index"] = index;
            using var outParams = laptop.InvokeMethod("GetFanIndexValue", inParams, null);
            return outParams?["Temperture"] is { } temperature && outParams["Value"] is { } speed ? (Convert.ToByte(temperature), Convert.ToByte(speed)) : null;
        }
        catch (Exception ex)
        {
            LastError = $"GetFanIndexValue: {ex.Message}";
            return null;
        }
        finally { _lock.Release(); }
    }

    public async Task<(bool Ok, byte R, byte G, byte B, byte Level, byte Status)> GetLightBarAsync(byte index = 0, CancellationToken ct = default)
    {
        if (_getInstance == null) return (false, 0, 0, 0, 0, 0);
        await AwayFromWindowAsync(ct);
        try
        {
            if (_getInstance is not { } laptop) return (false, 0, 0, 0, 0, 0);
            using var inParams = laptop.GetMethodParameters("GetLightBar");
            inParams["Index"] = index;
            using var outParams = laptop.InvokeMethod("GetLightBar", inParams, null);
            if (outParams == null) return (false, 0, 0, 0, 0, 0);

            byte r = Convert.ToByte(outParams["Red"] ?? 0);
            byte g = Convert.ToByte(outParams["Green"] ?? 0);
            byte b = Convert.ToByte(outParams["Blue"] ?? 0);
            byte level = Convert.ToByte(outParams["Level"] ?? 0);
            byte status = Convert.ToByte(outParams["Status"] ?? 0);
            return (true, r, g, b, level, status);
        }
        catch (Exception ex)
        {
            LastError = $"GetLightBar: {ex.Message}";
            return (false, 0, 0, 0, 0, 0);
        }
        finally
        {
            _lock.Release();
        }
    }

    public Task<bool> InvokeSetByteAsync(string methodName, byte value, CancellationToken ct = default)
        => InvokeSetNamedAsync(methodName, new Dictionary<string, object> { ["Data"] = value }, ct);

    public async Task<bool> InvokeSetNamedAsync(string methodName, Dictionary<string, object> args, CancellationToken ct = default)
    {
        if (_setInstance == null) return false;
        if (!Guard.MaySend(methodName))
        {
            LastError = $"{methodName}: команду заблоковано";
            return false;
        }
        await AwayFromWindowAsync(ct);
        try
        {
            // The program may have been closed while this waited.
            if (_setInstance is not { } laptop) return false;
            _settled.Change(Timeout.Infinite, Timeout.Infinite);
            if (!Guard.Before(methodName)) return false;
            using var inParams = laptop.GetMethodParameters(methodName);
            foreach (var kv in args)
            {
                inParams[kv.Key] = kv.Value;
            }
            using var _ = laptop.InvokeMethod(methodName, inParams, null);
            return true;
        }
        catch (Exception ex)
        {
            LastError = $"{methodName}: {ex.Message}";
            return false;
        }
        finally
        {
            if (_setInstance != null) _settled.Change(2000, Timeout.Infinite);
            _lock.Release();
        }
    }

    public void Dispose()
    {
        // A command that is on its way ends first; the next one finds nothing to talk to.
        bool isFree = _lock.Wait(1500);
        (var get, var set) = (_getInstance, _setInstance);
        (_getInstance, _setInstance) = (null, null);
        _settled.Dispose();
        if (isFree)
        {
            Guard.Survived();
            get?.Dispose();
            set?.Dispose();
            _lock.Release();
        }
    }
}
