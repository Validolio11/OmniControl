using HidSharp;

namespace OmniControl.Plugins.Peripherals;

public sealed record NovaHeadsetState(bool IsOn, int? Battery, bool IsCharging);

/// <summary>What is kept in the headset: the microphone from 0 to 15, the own voice from 0 to 10.</summary>
public sealed record NovaHeadsetSettings(int Microphone, int Sidetone, bool IsLimited);

/// <summary>SteelSeries Arctis Nova 5 and 5X through their USB receiver. Over Bluetooth the headset does not accept these commands.</summary>
public static class NovaHeadset
{
    private static readonly int[] ProductIds = { 0x2232, 0x2253 };
    private static readonly object Gate = new();
    private const uint ControlUsage = 0xFFC00001;
    public const int SidetoneSteps = 10;

    public const int MicrophoneSteps = 15;
    /// <summary>Brightness of the light that shows a muted microphone, from dark to full.</summary>
    private static readonly byte[] MuteLights = { 0, 1, 4, 10 };

    public static NovaHeadsetState? Read() => Ask(0xB0, 17, reply => Parse(reply));
    public static NovaHeadsetSettings? ReadSettings() => Ask(0x20, 65, reply => ParseSettings(reply));

    private static T? Ask<T>(byte question, int least, Func<byte[], T?> parse) where T : class => Open((stream, length) =>
    {
        Send(stream, length, question);
        for (int i = 0; i < 8; i++)
        {
            var reply = stream.Read();
            // HidSharp puts the report number in front of the data.
            if (reply.Length >= least && reply[1] == question) return parse(reply[1..]);
        }
        return null;
    });

    /// <summary>Null when the numbers make no sense, so nothing wrong is shown.</summary>
    public static NovaHeadsetSettings? ParseSettings(ReadOnlySpan<byte> reply)
        => reply.Length > 63 && reply[61] <= MicrophoneSteps && reply[62] <= SidetoneSteps && reply[63] <= 1 ? new NovaHeadsetSettings(reply[61], reply[62], reply[63] == 1) : null;

    public static NovaHeadsetState Parse(ReadOnlySpan<byte> status)
    {
        bool isOn = status[1] != 0x02;
        return new NovaHeadsetState(isOn, isOn && status[3] <= 100 ? status[3] : null, isOn && status[4] == 0x01);
    }

    /// <summary>How loud the user hears their own voice, from 0 to 10.</summary>
    public static bool SetSidetone(int step) => Set(0x39, Math.Clamp(step, 0, SidetoneSteps), save: true);
    /// <summary>Gain of the microphone in the headset itself, from 0 to 15.</summary>
    public static bool SetMicrophone(int step) => Set(0x37, Math.Clamp(step, 0, MicrophoneSteps), save: true);
    /// <summary>From 0, dark, to 3.</summary>
    public static bool SetMuteLight(int step) => Set(0xAE, MuteLights[Math.Clamp(step, 0, MuteLights.Length - 1)], save: true);
    /// <summary>Switches off after this many minutes without sound; 0 keeps the headset on.</summary>
    public static bool SetAutoOff(int minutes) => Set(0xA3, Math.Clamp(minutes, 0, 255), save: false);
    public static bool SetVolumeLimit(bool on) => Set(0x27, on ? 1 : 0, save: true);

    private static bool Set(byte command, int value, bool save) => Open<bool?>((stream, length) =>
    {
        Send(stream, length, command, (byte)value);
        if (save)
        {
            Send(stream, length, 0x09);
            Send(stream, length, 0x35, 0x01);
        }
        return true;
    }) == true;

    private static void Send(HidStream stream, int length, params byte[] command)
    {
        var packet = new byte[length];
        command.CopyTo(packet, 1);
        stream.Write(packet);
    }

    private static T? Open<T>(Func<HidStream, int, T?> use)
    {
        lock (Gate)
        {
            foreach (var device in DeviceList.Local.GetHidDevices(0x1038).Where(d => ProductIds.Contains(d.ProductID)))
            {
                try
                {
                    if (!device.GetReportDescriptor().DeviceItems.Any(i => i.Usages.GetAllValues().Contains(ControlUsage)) || !device.TryOpen(out var stream)) continue;
                    using (stream)
                    {
                        stream.ReadTimeout = 250;
                        stream.WriteTimeout = 500;
                        return use(stream, device.GetMaxOutputReportLength());
                    }
                }
                catch (Exception ex) when (ex is IOException or TimeoutException or NotSupportedException or UnauthorizedAccessException) { }
            }
            return default;
        }
    }
}
