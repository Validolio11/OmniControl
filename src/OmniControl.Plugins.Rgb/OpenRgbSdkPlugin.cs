using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using OmniControl.Core.Models;
using OmniControl.Core.Plugins;

namespace OmniControl.Plugins.Rgb;

/// <summary>
/// Zero-dependency TCP client for OpenRGB SDK Server (127.0.0.1:6742).
/// Allows OmniControl to unify lighting across any motherboard, RAM, GPU, or peripheral
/// supported by OpenRGB without running vendor RGB bloatware (Aura Sync / RGB Fusion / Prism).
/// </summary>
public sealed class OpenRgbSdkPlugin : ILightingPlugin
{
    private const string Host = "127.0.0.1";
    private const int Port = 6742;
    private const uint PacketSetClientName = 50;
    private const uint PacketRequestControllerCount = 0;
    private const uint PacketRequestControllerData = 1;
    private const uint PacketUpdateLeds = 1050;
    private const uint PacketSetCustomMode = 1100;

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private OpenRgbDeviceRecord[] _devices = [];
    private volatile bool _serverAvailable;

    public string Id => "rgb.openrgb";
    public string Name => "OpenRGB SDK Bridge";
    public string Description => "Підключається до локального OpenRGB SDK Server (порт 6742) для синхронізації підсвітки материнської плати, ОЗП, відеокарти й периферії.";
    public string Version => "1.0.0";
    public bool RequiresElevation => false;
    public bool IsSupported => true;
    private volatile bool _enabled = true;
    public bool IsEnabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value) StopAnimations();
        }
    }
    public string StatusMessage { get; private set; } = "Очікування перевірки OpenRGB SDK";

    private sealed record OpenRgbDeviceRecord(int Index, string Name, int LedCount)
    {
        private TcpClient? _active;
        // Only the latest connection may paint this device. Closing the old one also interrupts pending writes.
        public void Replace(TcpClient? client) => Interlocked.Exchange(ref _active, client)?.Dispose();
        public void Release(TcpClient client)
        {
            if (Interlocked.CompareExchange(ref _active, null, client) == client) client.Dispose();
        }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await RefreshControllersAsync(cancellationToken);
    }

    public async Task RefreshControllersAsync(CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            _serverAvailable = false;
            ReplaceDevices([]);

            // A refused connection takes seconds in Windows, so look for the server first.
            if (!System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == Port))
            {
                StatusMessage = "OpenRGB не запущено";
                return;
            }

            try
            {
                using var client = new TcpClient();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(3));

                await client.ConnectAsync(Host, Port, cts.Token);
                using var stream = client.GetStream();

                // Register client name
                var nameBytes = Encoding.ASCII.GetBytes("OmniControl\0");
                await SendPacketAsync(stream, 0, PacketSetClientName, nameBytes, cts.Token);

                // Request controller count
                await SendPacketAsync(stream, 0, PacketRequestControllerCount, Array.Empty<byte>(), cts.Token);
                var countPayload = await ReadPacketPayloadAsync(stream, cts.Token);
                if (countPayload.Length < 4)
                {
                    StatusMessage = "OpenRGB SDK відповів некоректно.";
                    return;
                }

                uint count = Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(countPayload), 64u);
                var devices = new List<OpenRgbDeviceRecord>();

                for (int i = 0; i < count; i++)
                {
                    await SendPacketAsync(stream, (uint)i, PacketRequestControllerData, Array.Empty<byte>(), cts.Token);
                    var devPayload = await ReadPacketPayloadAsync(stream, cts.Token);
                    if (ParseController(devPayload) is { LedCount: > 0 } found)
                        devices.Add(new OpenRgbDeviceRecord(i, found.Name, found.LedCount));
                }

                ReplaceDevices(devices.ToArray());
                _serverAvailable = true;
                StatusMessage = $"Підключено до OpenRGB SDK (контролерів: {devices.Count})";
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                _serverAvailable = false;
                StatusMessage = "OpenRGB SDK не запущено (порт 6742) — працюють нативні RGB-модулі";
            }
        }
        finally { _refreshLock.Release(); }
    }

    public async Task<IReadOnlyList<RgbZoneInfo>> GetZonesAsync(CancellationToken cancellationToken = default)
    {
        if (!_serverAvailable)
            await RefreshControllersAsync(cancellationToken);

        return _devices.Select(d => new RgbZoneInfo
        {
            Id = $"openrgb_{d.Index}",
            Name = d.Name,
            DeviceName = d.Name,
            ProviderName = "OpenRGB SDK",
            SupportsSoftwareEffects = true,
            CurrentColor = new RgbColor(0, 212, 255),
            BrightnessPercent = 100,
            EffectMode = RgbEffectMode.Static
        }).ToList();
    }

    public Task<bool> ApplyZoneAsync(string zoneId, RgbColor color, int brightnessPercent, RgbEffectMode mode, CancellationToken cancellationToken = default)
        => ApplyZoneAsync(zoneId, new LightState(color.Hex, brightnessPercent, mode), cancellationToken);

    public async Task<bool> ApplyZoneAsync(string zoneId, LightState state, CancellationToken cancellationToken = default)
    {
        if (!zoneId.StartsWith("openrgb_") || !int.TryParse(zoneId["openrgb_".Length..], out int index))
            return false;

        var dev = _devices.FirstOrDefault(d => d.Index == index);
        if (dev == null || !IsEnabled) return false;

        return await SendColorToDeviceAsync(dev, state, cancellationToken);
    }

    private async Task<bool> SendColorToDeviceAsync(OpenRgbDeviceRecord dev, LightState state, CancellationToken ct)
    {
        var client = new TcpClient();
        dev.Replace(client);
        bool keep = false;
        try
        {
            if (!IsEnabled || !Array.Exists(_devices, d => ReferenceEquals(d, dev))) return false;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMilliseconds(700));
            await client.ConnectAsync(Host, Port, cts.Token);
            var stream = client.GetStream();
            await SendPacketAsync(stream, (uint)dev.Index, PacketSetCustomMode, Array.Empty<byte>(), cts.Token);

            int ledCount = Math.Min(dev.LedCount, ushort.MaxValue);
            // Payload: 4 bytes total size + 2 bytes ledCount + ledCount * 4 bytes (R,G,B,0)
            var payload = new byte[4 + 2 + (ledCount * 4)];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), (uint)payload.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4, 2), (ushort)ledCount);
            var brush = new LightBrush(state);
            async Task PaintAsync(CancellationToken token)
            {
                double now = LightingPattern.Now;
                for (int i = 0; i < ledCount; i++)
                {
                    // OpenRGB does not tell where the LEDs are; a strip as long as a keyboard is a fair guess.
                    double x = ledCount == 1 ? 0 : ((double)i / (ledCount - 1) - 0.5) * 300;
                    var c = brush.At(now, x, 0);
                    int offset = 6 + i * 4;
                    (payload[offset], payload[offset + 1], payload[offset + 2]) = (c.R, c.G, c.B);
                }
                await SendPacketAsync(stream, (uint)dev.Index, PacketUpdateLeds, payload, token);
            }

            await PaintAsync(cts.Token);
            if (state.Brightness > 0 && LightingPattern.IsAnimated(state.Effect))
            {
                keep = true;
                _ = AnimateAsync(dev, client, PaintAsync);
            }
            return true;
        }
        catch
        {
            _serverAvailable = false;
            return false;
        }
        finally { if (!keep) dev.Release(client); }
    }

    private async Task AnimateAsync(OpenRgbDeviceRecord dev, TcpClient client, Func<CancellationToken, Task> paint)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (IsEnabled && await timer.WaitForNextTickAsync().ConfigureAwait(false))
            {
                if (!client.Connected) break;
                using var frame = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await paint(frame.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            if (ex is IOException or SocketException) _serverAvailable = false;
        }
        finally { dev.Release(client); }
    }

    private static async Task SendPacketAsync(NetworkStream stream, uint deviceIndex, uint packetId, byte[] payload, CancellationToken ct)
    {
        var header = new byte[16];
        header[0] = (byte)'O';
        header[1] = (byte)'R';
        header[2] = (byte)'G';
        header[3] = (byte)'B';
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), deviceIndex);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), packetId);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12, 4), (uint)payload.Length);

        await stream.WriteAsync(header, ct);
        if (payload.Length > 0)
            await stream.WriteAsync(payload, ct);
    }

    private static async Task<byte[]> ReadPacketPayloadAsync(NetworkStream stream, CancellationToken ct)
    {
        var header = new byte[16];
        await ReadExactAsync(stream, header, ct);
        if (header[0] != (byte)'O' || header[1] != (byte)'R' || header[2] != (byte)'G' || header[3] != (byte)'B')
            throw new IOException("Invalid OpenRGB packet header.");
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12, 4));
        if (size == 0) return Array.Empty<byte>();
        if (size > 1024 * 1024) throw new IOException($"OpenRGB packet too large ({size} bytes).");
        var data = new byte[size];
        await ReadExactAsync(stream, data, ct);
        return data;
    }

    private static async Task ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read, buffer.Length - read), ct);
            if (n == 0) throw new IOException("OpenRGB connection closed.");
            read += n;
        }
    }

    /// <summary>
    /// Reads the name and the number of LEDs. Protocol 0: size, type, then texts with a length in front,
    /// the modes, the zones, the LEDs. Everything before the LEDs has to be walked through.
    /// </summary>
    public static (string Name, int LedCount)? ParseController(byte[] data)
    {
        try
        {
            using var reader = new BinaryReader(new MemoryStream(data));
            string Text() => Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadUInt16())).TrimEnd('\0');
            void Skip(int bytes) => reader.BaseStream.Seek(bytes, SeekOrigin.Current);

            Skip(8);
            string name = Text();
            for (int i = 0; i < 4; i++) Text(); // description, version, serial, location
            int modes = reader.ReadUInt16();
            Skip(4);
            for (int i = 0; i < modes; i++)
            {
                Text();
                Skip(9 * 4); // value, flags, speed range, colour range, speed, direction, colour mode
                Skip(reader.ReadUInt16() * 4);
            }
            int zones = reader.ReadUInt16();
            for (int i = 0; i < zones; i++)
            {
                Text();
                Skip(4 * 4); // type, smallest, largest and present number of LEDs
                Skip(reader.ReadUInt16());
            }
            return (name, reader.ReadUInt16());
        }
        catch (Exception ex) when (ex is IOException or ArgumentException) { return null; }
    }

    private void ReplaceDevices(OpenRgbDeviceRecord[] devices)
    {
        foreach (var device in Interlocked.Exchange(ref _devices, devices)) device.Replace(null);
    }

    private void StopAnimations()
    {
        foreach (var device in _devices) device.Replace(null);
    }

    public void Dispose() => IsEnabled = false;
}
