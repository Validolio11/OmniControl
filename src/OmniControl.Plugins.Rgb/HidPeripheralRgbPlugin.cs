using System.Buffers.Binary;
using System.Diagnostics;
using HidSharp;
using HidSharp.Reports;
using Microsoft.Win32;
using OmniControl.Core.Models;
using OmniControl.Core.Plugins;
using OmniControl.Plugins.Peripherals;

namespace OmniControl.Plugins.Rgb;

/// <summary>
/// Lighting of any device that follows the HID LampArray standard (Windows Dynamic Lighting), such as
/// the mouse and keyboard behind the ASUS ROG Omni receiver. The standard only sets colours, so the
/// effects are drawn here.
/// </summary>
public sealed class HidPeripheralRgbPlugin : ILightingPlugin
{
    private const uint LampArrayUsagePage = 0x0059;
    private const uint LampArrayUsage = 0x0001;

    private readonly object _sync = new();
    private readonly List<LampZone> _zones = new();
    private readonly Dictionary<int, LampFrameClock> _clocks = new();
    public RogFeedback Feedback { get; } = new();
    private volatile bool _keyboardFeedback, _mouseFeedback;
    private volatile KeyboardLamps? _falchion;
    private volatile LampZone? _activeKeyboard;
    public bool HasKeyBindings => IsEnabled && _falchion?.HasBindings == true;

    public void React(byte usage)
    {
        if (_keyboardFeedback && IsEnabled && _activeKeyboard?.Playing == true && _falchion?.TryPlace(usage, out var place) == true)
            Feedback.Hit(place, LightingPattern.Now);
    }

    public bool FlashKeyboard()
    {
        // Asked from the window, and the lock may be held by a search for devices.
        if (!IsEnabled || !_keyboardFeedback || _activeKeyboard?.Playing != true) return false;
        Feedback.Flash(LightingPattern.Now);
        return true;
    }

    public void ConfigureFeedback(DevicePreferences options)
    {
        Feedback.Configure(options);
        bool keyboard = options.IdleLights || options.FlashCharge || options.Response != KeyResponse.None;
        bool mouse = options.FollowMouse && options.Response != KeyResponse.None;
        bool changeKeys = keyboard != _keyboardFeedback, changeMouse = mouse != _mouseFeedback;
        (_keyboardFeedback, _mouseFeedback) = (keyboard, mouse);
        if (!changeKeys && !changeMouse) return;
        // Only reopen an already controlled zone. A device without a saved light belongs to its owner.
        _ = Task.Run(() => { lock (_sync)
        {
            foreach (var zone in _zones)
                if ((zone.IsFalchion && changeKeys || zone.IsOmniMouse && changeMouse) && zone.HasLight &&
                    _clocks.TryGetValue(zone.FrameMs, out var clock))
                {
                    var state = zone.State;
                    var center = _falchion?.Center ?? default;
                    _ = Task.Run(() => zone.Apply(state, this, clock, center, refresh: true));
                }
        } });
    }
    private readonly System.Threading.Timer _changed;
    private HashSet<string> _paths;
    private bool _stale = true, _disposed;

    public HidPeripheralRgbPlugin()
    {
        _changed = new System.Threading.Timer(_ => ZonesChanged?.Invoke());
        _paths = DevicePaths();
        DeviceList.Local.Changed += OnDevicesChanged;
    }

    private static HashSet<string> DevicePaths() => DeviceList.Local.GetHidDevices().Select(d => d.DevicePath).ToHashSet();

    /// <summary>A device was plugged in, woke up or went away. It comes back with its own colours.</summary>
    public event Action? ZonesChanged;

    public string Id => "rgb.hid";
    public string Name => "HID LampArray";
    public string Description => "Підсвітка мишей, клавіатур та іншої периферії зі стандартом LampArray, без програм виробника.";
    public string Version => "2.0.0";
    public bool RequiresElevation => false;
    public bool IsSupported { get { lock (_sync) return _zones.Count > 0; } }
    private volatile bool _enabled = true;
    public bool IsEnabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            // Switched in the window; a device that hangs is waited for elsewhere.
            if (!value) _ = Task.Run(() => { lock (_sync) foreach (var zone in _zones) zone.Stop(); });
        }
    }
    public string StatusMessage { get; private set; } = "Очікування пошуку";

    private sealed class LampZone : IDisposable
    {
        public required string ZoneId { get; set; }
        public required string Name { get; init; }
        public required string DeviceName { get; init; }
        public required HidDevice Device { get; init; }
        public bool IsAsusMouse { get; init; }
        public bool IsOmniMouse => IsAsusMouse && Device.ProductID == AsusReceiver.ProductId;
        public bool IsFalchion { get; init; }
        public bool HasLight { get; private set; }
        public bool Playing => _animation?.IsPlaying == true &&
            State is { Brightness: > 0, Effect: not RgbEffectMode.Off };
        public KeyboardLamps? Keyboard { get; init; }
        public int LampCount { get; init; }
        public int FrameMs { get; init; }
        public byte RangeReportId { get; init; }
        public int RangeReportLength { get; init; }
        public byte ControlReportId { get; init; }
        public int ControlReportLength { get; init; }

        public LightState State { get; set; } = new("#00D4FF", 80, RgbEffectMode.Static);
        private readonly object _write = new();
        private readonly object _send = new();
        private LampFrameClock.Playback? _animation;
        private long? _lastFrame;
        private int _generation;

        private bool _disposed;
        public Task<bool> Apply(LightState state, HidPeripheralRgbPlugin plugin, LampFrameClock clock, KeyPlace center, bool refresh = false)
        {
            lock (_write)
            {
                if (_disposed || !plugin.IsEnabled || refresh && !ReferenceEquals(State, state)) return Task.FromResult(false);
                int generation = Interlocked.Increment(ref _generation);
                Stop();
                State = state;
                HasLight = state is { Brightness: > 0, Effect: not RgbEffectMode.Off };
                bool feedback = HasLight && (IsFalchion && plugin._keyboardFeedback || IsOmniMouse && plugin._mouseFeedback);
                // The mouse's built-in pulse and rainbow have independent clocks, even at 1×.
                // Only steady light and off may go to its persistent profile.
                bool ownLight = !refresh && !feedback && IsAsusMouse && !LightingPattern.IsAnimated(state.Effect) && SetOwnLight(state, LightingPattern.At(state with { Brightness = 100 }, 0, center.X, center.Y).ForLamps());
                if (!ownLight && Device.ProductID == AsusReceiver.ProductId) AsusReceiver.AllowColours();
                if (!Device.TryOpen(out var stream)) return Task.FromResult(ownLight);
                stream.ReadTimeout = 500;
                stream.WriteTimeout = 500;
                bool keep = false;
                try
                {
                    if (ownLight)
                    {
                        // Give the lamps back to the mouse, or it would keep showing the last outside colour.
                        if (ControlReportLength >= 2) stream.SetFeature(BuildLampArrayControlReport(ControlReportId, ControlReportLength, autonomousMode: true));
                        return Task.FromResult(true);
                    }
                    if (ControlReportLength >= 2) stream.SetFeature(BuildLampArrayControlReport(ControlReportId, ControlReportLength, autonomousMode: false));
                    var frames = new LampFrames(state, Keyboard, center, RangeReportId, RangeReportLength, LampCount,
                        feedback ? plugin.Feedback : null, IsOmniMouse);
                    if (feedback || LightingPattern.IsAnimated(state.Effect) && state.Brightness > 0)
                    {
                        void Close()
                        {
                            try
                            {
                                // Only restore if nothing newer took over the zone in the meantime.
                                if (frames.NeedsRestore && Volatile.Read(ref _generation) == generation)
                                    Send(stream, frames, LightingPattern.Now, restore: true);
                            }
                            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException) { }
                            finally
                            {
                                if (IsFalchion && Volatile.Read(ref _generation) == generation) plugin.Feedback.ClearHit();
                                stream.Dispose();
                            }
                        }
                        _animation = clock.Join(timestamp => Send(stream, frames, timestamp),
                            Close, Keyboard != null, () => _ = ReviveAsync(state, plugin, clock, center));
                        keep = true;
                        return _animation.FirstFrame;
                    }
                    Send(stream, frames, LightingPattern.Now);
                    return Task.FromResult(true);
                }
                catch (Exception ex) when (ex is IOException or TimeoutException) { return Task.FromResult(ownLight); }
                finally { if (!keep) stream.Dispose(); }
            }
        }

        private int _isReviving;

        /// <summary>A device that missed one frame, asleep or just after a sleep of the computer, gets its effect back when it answers again.</summary>
        private async Task ReviveAsync(LightState state, HidPeripheralRgbPlugin plugin, LampFrameClock clock, KeyPlace center)
        {
            if (Interlocked.Exchange(ref _isReviving, 1) == 1) return;
            try
            {
                do
                {
                    await Task.Delay(5000).ConfigureAwait(false);
                    lock (_write)
                    {
                        // The device has gone for good, or a light chosen since then already plays.
                        if (_disposed || !plugin.IsEnabled || _animation is not { IsPlaying: false }) return;
                        // Chosen while the device was silent, a new light is the one to bring back.
                        state = State;
                    }
                } while (!await Apply(state, plugin, clock, center, refresh: true).ConfigureAwait(false));
            }
            finally { Volatile.Write(ref _isReviving, 0); }
        }

        private static bool SetOwnLight(LightState state, RgbColor c)
        {
            int mode = state.Brightness == 0 || state.Effect == RgbEffectMode.Off ? 0xF0 : 0;
            return AsusMouse.SetLight((byte)mode, state.Brightness, c.R, c.G, c.B);
        }

        private void Send(HidStream stream, LampFrames frames, double timestamp, bool restore = false)
        {
            lock (_send)
            {
                var reports = frames.Render(timestamp, restore);
                if (reports.Length == 0) return;
                // A new choice may interrupt a running effect between ticks. It shares the same limit.
                if (_lastFrame is long last)
                {
                    double remaining = FrameMs - Stopwatch.GetElapsedTime(last).TotalMilliseconds;
                    if (remaining > 1000) throw new TimeoutException("LampArray is not ready for another update.");
                    if (remaining > 0) Thread.Sleep((int)Math.Ceiling(remaining));
                }
                foreach (var report in reports) stream.SetFeature(report);
                _lastFrame = Stopwatch.GetTimestamp();
            }
        }

        public void Stop()
        {
            lock (_write)
            {
                _animation?.Dispose();
                _animation = null;
            }
        }

        public void Dispose() { lock (_write) { _disposed = true; Stop(); } }
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.Run(Scan, cancellationToken);

    private void OnDevicesChanged(object? sender, DeviceListChangedEventArgs e)
    {
        // Windows reports disks, screens and sound here as well. Only a real change of the devices counts, or every light would blink.
        var now = DevicePaths();
        lock (_sync)
        {
            if (_disposed || now.SetEquals(_paths)) return;
            _paths = now;
            _stale = true;
            // One device reports several interfaces in a row.
            _changed.Change(1200, Timeout.Infinite);
        }
    }

    private void Scan()
    {
        lock (_sync)
        {
            if (!_stale) return;
            _stale = false;
            var found = new List<LampZone>();
            foreach (var device in DeviceList.Local.GetHidDevices())
            {
                // A device that is still here keeps its zone, and its effect keeps running.
                if (_zones.Find(z => z.Device.DevicePath == device.DevicePath) is { } known) found.Add(known);
                else if (TryInspectLampArray(device, out var zone)) found.Add(zone);
            }
            foreach (var gone in _zones.Except(found)) gone.Dispose();
            _zones.Clear();
            _zones.AddRange(found);
            _activeKeyboard = found.FirstOrDefault(z => z.IsFalchion);
            _falchion = _activeKeyboard?.Keyboard;
            foreach (var same in _zones.GroupBy(z => z.ZoneId).Where(g => g.Count() > 1).ToList())
                foreach (var (zone, i) in same.Skip(1).Select((z, i) => (z, i))) zone.ZoneId += $"_{i + 2}";
            StatusMessage = $"Зон: {_zones.Count}";
        }
    }

    public Task<IReadOnlyList<RgbZoneInfo>> GetZonesAsync(CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<RgbZoneInfo>>(() =>
    {
        Scan();
        string? rival = RivalProgram();
        lock (_sync)
        {
            return _zones.Select(z => new RgbZoneInfo
            {
                Id = z.ZoneId,
                Name = z.Name,
                DeviceName = z.DeviceName,
                ProviderName = "HID LampArray",
                SupportsSoftwareEffects = true,
                KeyLights = z.Keyboard?.Points,
                Size = z.Keyboard?.Size,
                CurrentColor = RgbColor.FromHex(z.State.Hex),
                BrightnessPercent = z.State.Brightness,
                EffectMode = z.State.Effect,
                Rival = IsWindowsInControl(z.Device.DevicePath) ? "Динамічне підсвічування Windows" : z.Device.VendorID == 0x0B05 ? rival : null
            }).ToList();
        }
    }, cancellationToken);

    public Task<bool> ApplyZoneAsync(string zoneId, RgbColor color, int brightnessPercent, RgbEffectMode mode, CancellationToken cancellationToken = default)
        => ApplyZoneAsync(zoneId, new LightState(color.Hex, brightnessPercent, mode), cancellationToken);

    public Task<bool> ApplyZoneAsync(string zoneId, LightState state, CancellationToken cancellationToken = default)
    {
        LampZone? zone;
        LampFrameClock clock;
        KeyPlace center;
        lock (_sync)
        {
            zone = _zones.Find(z => z.ZoneId == zoneId);
            if (zone == null) return Task.FromResult(false);
            if (!_clocks.TryGetValue(zone.FrameMs, out clock!))
                _clocks[zone.FrameMs] = clock = new LampFrameClock(zone.FrameMs);
            center = _zones.Find(z => z.Keyboard != null)?.Keyboard?.Center ?? default;
        }
        return Task.Run(() => zone.Apply(state with { Brightness = Math.Clamp(state.Brightness, 0, 100) }, this, clock, center), cancellationToken);
    }

    /// <summary>Windows drives a device by itself while Dynamic Lighting is on for it.</summary>
    private static bool IsWindowsInControl(string devicePath)
    {
        const string root = @"Software\Microsoft\Lighting";
        using var all = Registry.CurrentUser.OpenSubKey(root);
        if (all?.GetValue("AmbientLightingEnabled") is not 1) return false;
        string name = devicePath.Replace(@"\\?\", "", StringComparison.Ordinal).Replace('\\', '#');
        using var devices = all.OpenSubKey("Devices");
        string? key = devices?.GetSubKeyNames().FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
        using var device = key == null ? null : devices!.OpenSubKey(key);
        return device?.GetValue("AmbientLightingEnabled") is not 0;
    }

    private static string? RivalProgram()
    {
        foreach (var (process, name) in new[] { ("LightingService", "ASUS Aura"), ("ArmouryCrate.UserSessionHelper", "Armoury Crate"), ("ArmouryCrate", "Armoury Crate") })
        {
            var running = Process.GetProcessesByName(process);
            foreach (var p in running) p.Dispose();
            if (running.Length > 0) return name;
        }
        return null;
    }

    private static bool TryInspectLampArray(HidDevice dev, out LampZone entry)
    {
        entry = null!;
        try
        {
            int maxFeat = dev.GetMaxFeatureReportLength();
            if (maxFeat < 10) return false;

            var rd = dev.GetReportDescriptor();
            if (!HasLampArrayUsage(rd)) return false;

            var attrReport = FindFeatureReport(rd, 0x01);
            var rangeReport = FindFeatureReport(rd, 0x05);
            var ctrlReport = FindFeatureReport(rd, 0x06);
            if (attrReport == null || rangeReport == null) return false;

            if (!dev.TryOpen(out var stream)) return false;
            using (stream)
            {
                stream.ReadTimeout = 500;
                stream.WriteTimeout = 500;
                var attrBuf = new byte[Math.Max(attrReport.Length, maxFeat)];
                attrBuf[0] = attrReport.ReportID;
                stream.GetFeature(attrBuf);

                int lampCount = attrBuf.Length >= 3
                    ? BinaryPrimitives.ReadUInt16LittleEndian(attrBuf.AsSpan(1, 2))
                    : 0;
                if (lampCount <= 0) return false;

                uint kindCode = attrBuf.Length >= 19
                    ? BinaryPrimitives.ReadUInt32LittleEndian(attrBuf.AsSpan(15, 4))
                    : 0;

                string product = SafeProductName(dev);
                string kindLabel = MapLampArrayKind(kindCode);
                // Two devices behind the ROG receiver share its name, so the kind has to tell them apart.
                string displayName = product.Contains("ROG", StringComparison.OrdinalIgnoreCase) ? $"{kindLabel} ROG" : $"{kindLabel} {product}";
                uint interval = attrBuf.Length >= 23 ? BinaryPrimitives.ReadUInt32LittleEndian(attrBuf.AsSpan(19, 4)) : 0;
                KeyboardLamps? keyboard = null;
                uint width = BinaryPrimitives.ReadUInt32LittleEndian(attrBuf.AsSpan(3));
                uint height = attrBuf.Length >= 11 ? BinaryPrimitives.ReadUInt32LittleEndian(attrBuf.AsSpan(7)) : 0;
                if (kindCode == 1 && dev.VendorID == 0x0B05 && lampCount == 82 &&
                    width == 305790 && height == 110190)
                {
                    // The receiver's product string is shared with the mouse. Identify this keyboard
                    // by its LampArray geometry, then verify the eight-slot format before using it.
                    displayName = "ROG Falchion RX Low Profile";
                    if (maxFeat == KeyboardLamps.ReportSize && FindFeatureReport(rd, 3)?.Length == maxFeat &&
                        FindFeatureReport(rd, 4) is { Length: KeyboardLamps.ReportSize } multi &&
                        multi.DataItems.Any(d => d.ElementBits == 16 && d.ElementCount == 8 && d.Usages.GetAllValues().Contains(0x00590021u)))
                    {
                        try { keyboard = KeyboardLamps.Read(lampCount, width, height, stream.GetFeature); }
                        catch (Exception ex) when (ex is IOException or TimeoutException or NotSupportedException)
                        {
                            // A sleeping receiver may still support the ordinary whole-keyboard report.
                        }
                    }
                }

                entry = new LampZone
                {
                    // The path ends with a number that changes with the port; the interface before it does not.
                    ZoneId = $"hid_{dev.VendorID:X4}_{dev.ProductID:X4}_{kindCode}",
                    Name = displayName,
                    DeviceName = product,
                    Device = dev,
                    IsAsusMouse = dev.VendorID == 0x0B05 && kindCode == 2,
                    IsFalchion = displayName == "ROG Falchion RX Low Profile" && dev.ProductID is AsusReceiver.ProductId or 0x1B06,
                    Keyboard = keyboard,
                    LampCount = lampCount,
                    FrameMs = Math.Clamp((int)Math.Ceiling(interval / 1000.0), 66, 500),
                    RangeReportId = rangeReport.ReportID,
                    RangeReportLength = Math.Max(rangeReport.Length, maxFeat),
                    ControlReportId = ctrlReport?.ReportID ?? 0x06,
                    ControlReportLength = ctrlReport != null ? Math.Max(ctrlReport.Length, maxFeat) : 0
                };
                return true;
            }
        }
        catch
        {
            return false;
        }
    }

    public static byte[] BuildLampArrayControlReport(byte reportId, int reportLength, bool autonomousMode)
    {
        var buf = new byte[Math.Max(reportLength, 2)];
        buf[0] = reportId;
        buf[1] = autonomousMode ? (byte)0x01 : (byte)0x00;
        return buf;
    }

    public static byte[] BuildLampRangeUpdateReport(
        byte reportId,
        int reportLength,
        ushort lampIdStart,
        ushort lampIdEnd,
        byte r,
        byte g,
        byte b,
        byte intensity)
    {
        var buf = new byte[Math.Max(reportLength, 10)];
        buf[0] = reportId;
        buf[1] = 0x01; // LampUpdateFlags: UpdateComplete
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(2, 2), lampIdStart);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), lampIdEnd);
        buf[6] = r;
        buf[7] = g;
        buf[8] = b;
        buf[9] = intensity;
        return buf;
    }

    private static bool HasLampArrayUsage(ReportDescriptor rd)
    {
        foreach (var item in rd.DeviceItems)
        {
            foreach (var usage in item.Usages.GetAllValues())
            {
                if (((usage >> 16) & 0xFFFF) == LampArrayUsagePage && (usage & 0xFFFF) == LampArrayUsage)
                    return true;
            }
        }
        return false;
    }

    private static Report? FindFeatureReport(ReportDescriptor rd, byte reportId)
        => rd.FeatureReports.FirstOrDefault(r => r.ReportID == reportId);

    private static string SafeProductName(HidDevice dev)
    {
        try
        {
            var name = dev.GetProductName();
            if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
        }
        catch { }
        return $"HID {dev.VendorID:X4}:{dev.ProductID:X4}";
    }

    private static string MapLampArrayKind(uint kind) => kind switch
    {
        1 => "Клавіатура",
        2 => "Миша",
        3 => "Геймпад",
        4 => "Периферія",
        5 => "Освітлення",
        6 => "Індикатор",
        7 => "Корпус",
        _ => "Підсвітка"
    };

    public void Dispose()
    {
        DeviceList.Local.Changed -= OnDevicesChanged;
        // The program ends even when a device does not answer.
        Task.Run(() =>
        {
            lock (_sync)
            {
                _disposed = true;
                _changed.Dispose();
                foreach (var zone in _zones) zone.Dispose();
                _zones.Clear();
                _falchion = null;
                _activeKeyboard = null;
            }
        }).Wait(1500);
    }
}
