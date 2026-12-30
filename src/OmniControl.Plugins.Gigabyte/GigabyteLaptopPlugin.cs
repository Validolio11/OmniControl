using OmniControl.Core.Models;
using OmniControl.Core.Plugins;
using OmniControl.Core.Services;

namespace OmniControl.Plugins.Gigabyte;

/// <summary>
/// Full Gigabyte / AORUS laptop plugin: sensors, fans, curves, power/battery limits, toggles, and RGB.
/// </summary>
public sealed class GigabyteLaptopPlugin : ISensorProviderPlugin, IFanAndPowerPlugin, ILightingPlugin
{
    private readonly ILaptopBus _wmi;
    private readonly LaptopLights _lights;

    public GigabyteLaptopPlugin() : this(new GigabyteWmiClient(), new LaptopLights()) { }
    /// <summary>For tests, which bring a laptop of their own.</summary>
    internal GigabyteLaptopPlugin(ILaptopBus laptop, LaptopLights lights) => (_wmi, _lights) = (laptop, lights);

    private HardwareSnapshot _slow = new();
    private int _reads;
    private RgbColor _keyboardColor = new(0, 212, 255);
    private int _keyboardBrightness = 80;
    private RgbEffectMode _keyboardEffect = RgbEffectMode.Static;

    private RgbColor _lightBarColor = new(0, 212, 255);
    private int _lightBarBrightness = 80;
    private RgbEffectMode _lightBarEffect = RgbEffectMode.Static;

    public string Id => "gigabyte.wmi";
    public string Name => "GIGABYTE / AORUS WMI Controller";
    public string Description => "Нативне керування кулерами, профілями живлення, лімітом заряду батареї та RGB на ноутбуках GIGABYTE / AORUS без Gigabyte Control Center.";
    public string Version => "1.0.0";
    public bool RequiresElevation => true;
    public bool IsSupported { get; private set; }
    public bool IsEnabled { get => _lights.IsEnabled; set => _lights.IsEnabled = value; }
    public string StatusMessage { get; private set; } = "Очікування ініціалізації";

    /// <summary>The BIOS command that switched the computer off last time, if there was one.</summary>
    public string? BlamedCommand => _wmi.Guard.Blamed;
    /// <summary>Commands that are not sent any more, until the user allows them again.</summary>
    public IReadOnlyList<string> BlockedCommands => _wmi.Guard.Blocked;
    public void AllowCommands() => _wmi.Guard.Forgive();

    /// <summary>The program of the maker writes to the same controller. Two of them undo each other.</summary>
    public static bool IsRivalRunning
    {
        get { var found = System.Diagnostics.Process.GetProcessesByName("GCC"); foreach (var p in found) p.Dispose(); return found.Length > 0; }
    }

    public int Priority => 100;
    public bool SupportsBatteryLimit => true;
    public bool SupportsFanCurve => true;
    public bool SupportsLaptopToggles => true;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await Task.Run(() =>
        {
            _wmi.Guard.Load();
            var connected = _wmi.ProbeAndConnect();
            _lights.Refresh();
            IsSupported = _wmi.IsHardwarePresent || _lights.HasDevices;

            if (!IsSupported)
            {
                StatusMessage = "Материнська плата GIGABYTE WMI ACPI не виявлена (плагін неактивний).";
                return;
            }

            if (connected)
            {
                StatusMessage = _lights.HasDevices
                    ? "Підключено до Gigabyte EC (GB_WMIACPI) + USB HID RGB"
                    : "Підключено до Gigabyte EC (GB_WMIACPI)";
            }
            else if (!ElevationHelper.IsAdministrator())
            {
                StatusMessage = _lights.HasDevices
                    ? "Підключено USB HID RGB; для кулерів і профілів запустіть як Адміністратор."
                    : "Виявлено GIGABYTE AORUS EC — запустіть як Адміністратор для керування.";
            }
            else
            {
                StatusMessage = $"Помилка підключення WMI: {_wmi.LastError}";
            }
        }, cancellationToken);

        if (_wmi.IsConnected)
        {
            var lb = await _wmi.GetLightBarAsync(0, cancellationToken);
            if (lb.Ok)
            {
                _lightBarColor = new RgbColor(lb.R, lb.G, lb.B);
                _lightBarBrightness = Math.Clamp(lb.Level * 25, 0, 100);
            }
        }
    }

    public async Task PopulateSnapshotAsync(HardwareSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        if (!_wmi.IsConnected) return;
        // Every question to the controller takes time, and switches change rarely.
        bool full = snapshot.IsFull || _reads++ % 5 == 0;

        var cpuTemp = await _wmi.GetScalarAsync("getCpuTemp", cancellationToken);
        var gpuTemp = await _wmi.GetScalarAsync("getGpuTemp1", cancellationToken);
        var rpm1Raw = await _wmi.GetScalarAsync("getRpm1", cancellationToken);
        var rpm2Raw = await _wmi.GetScalarAsync("getRpm2", cancellationToken);
        var cpuDutyRaw = await _wmi.GetScalarAsync("GetCPUFanDuty", cancellationToken);
        var gpuDutyRaw = await _wmi.GetScalarAsync("GetGPUFanDuty", cancellationToken);

        if (cpuTemp is > 0 and < 130) snapshot.CpuTempC = cpuTemp.Value;
        if (gpuTemp is > 0 and < 130) snapshot.GpuTempC = gpuTemp.Value;

        var rpm1 = Rpm(rpm1Raw ?? 0, _isLowByteFirst);
        var rpm2 = Rpm(rpm2Raw ?? 0, _isLowByteFirst);
        var cpuDuty = Percent(cpuDutyRaw ?? 0);
        var gpuDuty = Percent(gpuDutyRaw ?? 0);

        snapshot.Fans.RemoveAll(f => f.SourcePlugin == Id);
        // A question without an answer is not a fan that stands still.
        if (rpm1Raw != null || cpuDutyRaw != null) snapshot.Fans.Add(new FanChannelInfo
        {
            Id = "gb_cpu_fan",
            Name = "CPU Fan (AORUS EC)",
            Rpm = rpm1,
            DutyPercent = cpuDuty,
            SupportsControl = true,
            SourcePlugin = Id
        });
        if (rpm2Raw != null || gpuDutyRaw != null) snapshot.Fans.Add(new FanChannelInfo
        {
            Id = "gb_gpu_fan",
            Name = "GPU Fan (AORUS EC)",
            Rpm = rpm2,
            DutyPercent = gpuDuty,
            SupportsControl = true,
            SourcePlugin = Id
        });

        if (full) _slow = await ReadSlowAsync(cancellationToken);
        snapshot.BatteryPercent = _slow.BatteryPercent ?? snapshot.BatteryPercent;
        snapshot.BatteryChargeLimitPercent = _slow.BatteryChargeLimitPercent;
        snapshot.BatteryTempC = _slow.BatteryTempC;
        snapshot.WinKeyLocked = _slow.WinKeyLocked;
        snapshot.DynamicBoostEnabled = _slow.DynamicBoostEnabled;
        snapshot.AiBoostEnabled = _slow.AiBoostEnabled;
        snapshot.Graphics = _slow.Graphics;
        // The controller repeats the last temperature of a card that has no power.
        if (snapshot.Graphics == GraphicsMode.Saving) snapshot.GpuTempC = null;
        snapshot.CurrentFanMode = _slow.CurrentFanMode;
    }

    /// <summary>Only the two temperatures, for whoever asks for them all day.</summary>
    public async Task<(double? Processor, double? Card)> ReadHeatAsync(CancellationToken cancellationToken = default)
    {
        if (!IsEnabled || !_wmi.IsConnected) return (null, null);
        static double? Real(int? value) => value is > 0 and < 130 ? value : null;
        return (Real(await _wmi.GetScalarAsync("getCpuTemp", cancellationToken)), Real(await _wmi.GetScalarAsync("getGpuTemp1", cancellationToken)));
    }

    private async Task<HardwareSnapshot> ReadSlowAsync(CancellationToken cancellationToken)
    {
        var snapshot = new HardwareSnapshot();
        var battSoc = await _wmi.GetScalarAsync("GetBatteryRelativeStateOfCharge", cancellationToken);
        var chargePolicy = await _wmi.GetScalarAsync("GetChargePolicy", cancellationToken);
        var battTemp = await _wmi.GetScalarAsync("GetBatteryTemperature", cancellationToken);

        if (battSoc is >= 0 and <= 100) snapshot.BatteryPercent = battSoc.Value;
        snapshot.BatteryChargeLimitPercent = ChargeLimit(chargePolicy, await _wmi.GetScalarAsync("GetChargeStop", cancellationToken));

        if (battTemp is > 0)
        {
            // ACPI battery temp is often in 0.1K or °C
            double tempC = battTemp.Value > 2000
                ? Math.Round((battTemp.Value / 10.0) - 273.15, 1)
                : battTemp.Value;
            if (tempC is > 0 and < 130) snapshot.BatteryTempC = tempC;
        }

        var winLock = await _wmi.GetScalarAsync("GetWinkeyBlocking", cancellationToken);
        var dynBoost = await _wmi.GetScalarAsync("GetDynamicBoostStatus", cancellationToken);
        var aiBoost = await _wmi.GetScalarAsync("GetAIBoostStatus", cancellationToken);

        if (winLock.HasValue) snapshot.WinKeyLocked = winLock.Value != 0;
        if (dynBoost.HasValue) snapshot.DynamicBoostEnabled = dynBoost.Value != 0;
        if (aiBoost.HasValue) snapshot.AiBoostEnabled = aiBoost.Value != 0;
        snapshot.Graphics = await GetGraphicsAsync(cancellationToken);

        // Despite its name this is the gaming mode; the normal one is when nothing is set.
        var isGaming = await _wmi.GetScalarAsync("GetAutoFanStatus", cancellationToken);
        var isFixed = await _wmi.GetScalarAsync("GetFixedFanStatus", cancellationToken);
        var isStep = await _wmi.GetScalarAsync("GetStepFanStatus", cancellationToken);

        if (isFixed == 1) snapshot.CurrentFanMode = FanControlMode.Fixed;
        else if (isStep == 1) snapshot.CurrentFanMode = FanControlMode.CustomCurve;
        else snapshot.CurrentFanMode = isGaming == 1 ? FanControlMode.Turbo : FanControlMode.Auto;
        return snapshot;
    }

    private readonly SemaphoreSlim _fans = new(1, 1);

    /// <summary>One rule for the fans at a time, or two curves would be written into each other.</summary>
    private async Task<bool> AloneAsync(Func<Task<bool>> rule, CancellationToken cancellationToken)
    {
        if (!_wmi.IsConnected) return false;
        await _fans.WaitAsync(cancellationToken);
        try { return await rule(); }
        finally { _fans.Release(); }
    }

    public Task<bool> SetPerformanceProfileAsync(PerformanceProfile profile, CancellationToken cancellationToken = default)
        => AloneAsync(() => ProfileAsync(profile, cancellationToken), cancellationToken);
    public Task<bool> SetFanModeAsync(FanControlMode mode, int fixedDutyPercent = 50, CancellationToken cancellationToken = default)
        => AloneAsync(() => ModeAsync(mode, fixedDutyPercent, cancellationToken), cancellationToken);
    public Task<bool> ApplyFanCurveAsync(IReadOnlyList<FanCurvePoint> points, CancellationToken cancellationToken = default)
        => AloneAsync(() => CurveAsync(points, cancellationToken), cancellationToken);

    private async Task<bool> ProfileAsync(PerformanceProfile profile, CancellationToken cancellationToken)
    {
        // Every profile has a curve of its own. A laptop that keeps none is cooled by its own rules.
        return await TableAsync(FanTable.TableFor(profile), cancellationToken)
            || await ModeAsync(profile switch
            {
                PerformanceProfile.Turbo => FanControlMode.Turbo,
                PerformanceProfile.Silent when await _wmi.GetScalarAsync("GetSmartCool", cancellationToken) != null => FanControlMode.Silent,
                _ => FanControlMode.Auto
            }, 0, cancellationToken);
    }

    // Meaning of the commands: github.com/tangalbert919/gigabyte-laptop-wmi, the Linux driver for these laptops.
    private async Task<bool> ModeAsync(FanControlMode mode, int fixedDutyPercent, CancellationToken cancellationToken)
    {
        Task<bool> Send(string command, byte value) => _wmi.InvokeSetByteAsync(command, value, cancellationToken);

        // Older models have a quiet mode of their own. When it cannot be read, there is none, and a quiet curve does the same.
        bool hasQuiet = await _wmi.GetScalarAsync("GetSmartCool", cancellationToken) != null;
        if (mode == FanControlMode.Silent && !hasQuiet) return await CurveAsync(FanTable.Quiet, cancellationToken);

        // A steady speed is a curve as well, so the laptop raises it by itself when it gets hot.
        if (mode == FanControlMode.Fixed) return await CurveAsync(FanTable.Steady(fixedDutyPercent), cancellationToken);

        bool ok = await Send("SetFixedFanStatus", 0)
            && await Send("SetStepFanStatus", (byte)(mode == FanControlMode.CustomCurve ? 1 : 0))
            && await Send("SetAutoFanStatus", (byte)(mode == FanControlMode.Turbo ? 1 : 0));
        if (hasQuiet && ok) ok = await Send("SetSmartCool", (byte)(mode == FanControlMode.Silent ? 1 : 0));
        return ok;
    }

    private async Task<bool> CurveAsync(IReadOnlyList<FanCurvePoint> points, CancellationToken cancellationToken)
        => points.Count > 0 && await TableAsync(FanTable.Fill(points), cancellationToken);

    private async Task<bool> TableAsync(IReadOnlyList<(byte Temperature, byte Speed)> table, CancellationToken cancellationToken)
    {
        // The table goes first, while the laptop still cools itself: the mode must not start with an old one.
        var kept = new (byte Temperature, byte Speed)?[table.Count];
        for (int i = 0; i < kept.Length; i++) kept[i] = await _wmi.GetFanStepAsync((byte)i, cancellationToken);
        // Asked for again after a start or a sleep, the laptop often still has all of it.
        if (table.Select((t, i) => kept[i] == t).All(same => same) && await IsOnCurveAsync()) return true;

        // The program may end between two steps and the laptop goes on with both halves. Steps that begin earlier than the old ones
        // are written from the hot end, all others from the cold end: so neither half cools less than both curves do.
        bool isFromTop = table.Select((t, i) => kept[i] is { } old && t.Temperature <= old.Temperature).All(earlier => earlier);
        bool ok = await _wmi.InvokeSetByteAsync("SetFixedFanStatus", 0, cancellationToken);
        bool wroteStep = false;
        try
        {
            for (int n = 0; ok && n < table.Count; n++)
            {
                int i = isFromTop ? table.Count - 1 - n : n;
                if (kept[i] == table[i]) continue;
                wroteStep = true;
                // "Temperture" is how the BIOS spells it.
                ok = await _wmi.InvokeSetNamedAsync("SetFanIndexValue", new() { ["Index"] = (byte)i, ["Temperture"] = table[i].Temperature, ["Value"] = table[i].Speed }, cancellationToken)
                    && await _wmi.GetFanStepAsync((byte)i, cancellationToken) == table[i];
            }
            ok = ok && await _wmi.InvokeSetByteAsync("SetAutoFanStatus", 0, cancellationToken)
                && await _wmi.InvokeSetByteAsync("SetStepFanStatus", 1, cancellationToken)
                && await IsOnCurveAsync();
        }
        catch (OperationCanceledException) when (wroteStep)
        {
            await ModeAsync(FanControlMode.Auto, 0, CancellationToken.None);
            throw;
        }
        // Half a curve is worse than none.
        if (!ok) await ModeAsync(FanControlMode.Auto, 0, CancellationToken.None);
        return ok;

        async Task<bool> IsOnCurveAsync() => await _wmi.GetScalarAsync("GetStepFanStatus", cancellationToken) == 1
            && await _wmi.GetScalarAsync("GetFixedFanStatus", cancellationToken) == 0 && await _wmi.GetScalarAsync("GetAutoFanStatus", cancellationToken) == 0;
    }

    public async Task<bool> SetBatteryChargeLimitAsync(int maxPercent, CancellationToken cancellationToken = default)
    {
        if (!_wmi.IsConnected) return false;
        int limit = Math.Clamp(maxPercent, 60, 100);
        if (limit < 100 && !await _wmi.InvokeSetByteAsync("SetChargeStop", (byte)limit, cancellationToken)) return false;
        if (!await _wmi.InvokeSetByteAsync("SetChargePolicy", limit < 100 ? LimitOn : (byte)0, cancellationToken)) return false;

        // Only what the laptop itself reports counts as done.
        return ChargeLimit(await _wmi.GetScalarAsync("GetChargePolicy", cancellationToken), await _wmi.GetScalarAsync("GetChargeStop", cancellationToken)) == limit;
    }

    public Task<bool> SetWinKeyLockAsync(bool locked, CancellationToken cancellationToken = default)
        => _wmi.InvokeSetByteAsync("BlockWinkey", (byte)(locked ? 1 : 0), cancellationToken);

    public Task<bool> SetDynamicBoostAsync(bool enabled, CancellationToken cancellationToken = default)
        => _wmi.InvokeSetByteAsync("SetDynamicBoostStatus", (byte)(enabled ? 1 : 0), cancellationToken);

    // ===== Graphics =====

    /// <summary>The NVIDIA card is among the devices of Windows. Without power it is not.</summary>
    internal Func<bool> HasCard { get; init; } = DeviceNode.HasNvidia;

    /// <summary>Null on a laptop without the switch. 0 or 2 is the panel on the built-in card, depending on the model.</summary>
    public async Task<GraphicsMode?> GetGraphicsAsync(CancellationToken cancellationToken = default) => await _wmi.GetScalarAsync("GetPEG2orSG2", cancellationToken) switch
    {
        null => null,
        1 => GraphicsMode.Nvidia,
        _ => HasCard() ? GraphicsMode.Balanced : GraphicsMode.Saving
    };

    /// <summary>Which card the panel gets at the next start. The numbers are those the "MUX Switch" of Gigabyte Control Center sends.</summary>
    public Task<bool> SetGraphicsAsync(bool isNvidiaOnly, CancellationToken cancellationToken = default)
        => _wmi.InvokeSetByteAsync("SetPEG2orSG2", (byte)(isNvidiaOnly ? 1 : 0), cancellationToken);

    /// <summary>The power of the NVIDIA card, at once. Never without looking who uses it.</summary>
    public Task<bool> SetCardPowerAsync(bool on, CancellationToken cancellationToken = default)
        => _wmi.InvokeSetByteAsync("SetNvPowerConfig", (byte)(on ? 4 : 3), cancellationToken);

    // ===== ILightingPlugin =====


    public Task<IReadOnlyList<RgbZoneInfo>> GetZonesAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<RgbZoneInfo>>(() =>
        {
            if (!_lights.HasDevices) _lights.Refresh();
            if (!IsSupported && !_lights.HasDevices)
                return Array.Empty<RgbZoneInfo>();

            var zones = new List<RgbZoneInfo>();

            if (_lights.HasKeyboard || _wmi.IsHardwarePresent)
            {
                zones.Add(new RgbZoneInfo
                {
                    Id = "gb_keyboard",
                    Name = "Клавіатура ноутбука",
                    DeviceName = "GIGABYTE AORUS Keyboard",
                    ProviderName = _lights.HasKeyboard ? "GIGABYTE USB HID RGB" : Name,
                    SupportsSoftwareEffects = _lights.HasZonedKeyboard,
                    Size = _lights.HasZonedKeyboard ? ZonedKeyboard.Size : null,
                    CurrentColor = _keyboardColor,
                    BrightnessPercent = _keyboardBrightness,
                    EffectMode = _keyboardEffect
                });
            }

            if (_lights.HasBack || _wmi.IsHardwarePresent)
            {
                zones.Add(new RgbZoneInfo
                {
                    Id = "gb_lightbar",
                    Name = "Задня підсвітка",
                    DeviceName = "GIGABYTE AORUS LightBar",
                    ProviderName = _lights.HasBack ? "GIGABYTE USB HID RGB" : Name,
                    CurrentColor = _lightBarColor,
                    BrightnessPercent = _lightBarBrightness,
                    EffectMode = _lightBarEffect
                });
            }

            return zones;
        }, cancellationToken);
    }

    public Task<bool> ApplyZoneAsync(string zoneId, RgbColor color, int brightnessPercent, RgbEffectMode mode, CancellationToken cancellationToken = default)
        => ApplyZoneAsync(zoneId, new LightState(color.Hex, brightnessPercent, mode), cancellationToken);

    public async Task<bool> ApplyZoneAsync(string zoneId, LightState state, CancellationToken cancellationToken = default)
    {
        if (!IsEnabled || zoneId is not ("gb_keyboard" or "gb_lightbar")) return false;
        var color = RgbColor.FromHex(state.Hex);
        var mode = state.Effect;
        var bright = Math.Clamp(state.Brightness, 0, 100);
        // Software animations have no WMI equivalent. Never send their IDs to firmware.
        if (LightingPattern.IsSoftware(mode) || (zoneId == "gb_keyboard" && _lights.HasZonedKeyboard
            && LightingPattern.IsAnimated(mode)))
        {
            if (zoneId != "gb_keyboard" || !_lights.HasZonedKeyboard) return false;
            if (!await Task.Run(() => _lights.ApplyKeyboard(state with { Brightness = bright }), cancellationToken)) return false;
            (_keyboardColor, _keyboardBrightness, _keyboardEffect) = (color, bright, mode);
            return true;
        }
        var isOff = mode == RgbEffectMode.Off || bright == 0;
        byte wmiMode = mode switch
        {
            RgbEffectMode.Static => 1,
            RgbEffectMode.Breathing => 2,
            RgbEffectMode.ColorCycle => 3,
            RgbEffectMode.Wave => 4,
            RgbEffectMode.Off => 0,
            _ => 1
        };

        if (zoneId == "gb_keyboard")
        {
            _keyboardColor = color;
            _keyboardBrightness = bright;
            _keyboardEffect = mode;

            bool hidOk = await Task.Run(() => _lights.ApplyKeyboard(state with { Brightness = bright }), cancellationToken);
            if (hidOk) return true;

            if (!IsEnabled || !_wmi.IsConnected) return false;

            byte kbLevel = (byte)(isOff ? 0 : Math.Clamp((int)Math.Ceiling(bright / 25.0), 1, 4));
            bool kbOk = await _wmi.InvokeSetByteAsync("SetKeyBoardBackLight", kbLevel, cancellationToken);

            var rgbArgs = new Dictionary<string, object>
            {
                ["Area"] = (byte)0,
                ["Mode"] = wmiMode,
                ["Brightness"] = (byte)(isOff ? 0 : Math.Clamp(bright / 20, 1, 5)),
                ["Red"] = isOff ? (byte)0 : color.R,
                ["Green"] = isOff ? (byte)0 : color.G,
                ["Blue"] = isOff ? (byte)0 : color.B
            };
            return await _wmi.InvokeSetNamedAsync("SetRGBLed", rgbArgs, cancellationToken) && kbOk;
        }

        if (zoneId == "gb_lightbar")
        {
            _lightBarColor = color;
            _lightBarBrightness = bright;
            _lightBarEffect = mode;

            bool hidOk = await Task.Run(() => _lights.ApplyBack(color, bright, mode), cancellationToken);
            if (hidOk) return true;

            if (!IsEnabled || !_wmi.IsConnected) return false;

            var lbArgs = new Dictionary<string, object>
            {
                ["Index"] = (byte)0,
                ["Status"] = (byte)(isOff ? 0 : 1),
                ["Level"] = (byte)(isOff ? 0 : Math.Clamp((int)Math.Ceiling(bright / 25.0), 1, 4)),
                ["Red"] = isOff ? (byte)0 : color.R,
                ["Green"] = isOff ? (byte)0 : color.G,
                ["Blue"] = isOff ? (byte)0 : color.B
            };
            return await _wmi.InvokeSetNamedAsync("SetLightBar", lbArgs, cancellationToken);
        }

        return false;
    }

    /// <summary>The controller counts fan speed from 0 to 229; more than that means zero to it.</summary>
    private const double FullSpeed = 229;
    /// <summary>A fixed speed below this could leave a hot laptop without cooling.</summary>
    public const int LowestFixedPercent = FanTable.Lowest;

    public static int Percent(int raw) => (int)Math.Clamp(Math.Round(raw * 100 / FullSpeed), 0, 100);

    /// <summary>AORUS sends the high byte of the speed first. Two other families do not.</summary>
    public static int Rpm(int raw, bool isLowByteFirst) => isLowByteFirst ? raw : ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);

    private readonly bool _isLowByteFirst = Microsoft.Win32.Registry.GetValue(
        @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemFamily", null) is "GIGABYTE GAMING" or "GIGABYTE AERO";

    /// <summary>Bit 2 of the policy turns the charge limit on.</summary>
    public const byte LimitOn = 1 << 2;
    public static int? ChargeLimit(int? policy, int? stop)
        => policy == null ? null : (policy & LimitOn) == 0 ? 100 : stop is >= 60 and <= 100 ? stop : null;

    public void Dispose()
    {
        _lights.Dispose();
        _wmi.Dispose();
    }
}
