namespace OmniControl.Core.Models;

public sealed class AppSettings
{
    public DevicePreferences Accessories { get; set; } = new();
    public int PollingIntervalMs { get; set; } = 2000;
    public bool MinimizeToTray { get; set; } = true;
    public bool StartMinimized { get; set; } = false;
    public bool StartWithWindows { get; set; } = false;
    /// <summary>New versions from GitHub are installed while the window is closed.</summary>
    public bool UpdateAutomatically { get; set; } = true;
    public string LastVersion { get; set; } = "";

    public PerformanceProfile LastProfile { get; set; } = PerformanceProfile.Balanced;
    /// <summary>The program chooses the profile itself.</summary>
    public bool IsProfileAuto { get; set; }
    public FanControlMode LastFanMode { get; set; } = FanControlMode.Auto;
    public int LastFixedFanPercent { get; set; } = 50;
    public int BatteryChargeLimit { get; set; } = 80;

    /// <summary>Quiet profile and dim lights while the charger is unplugged.</summary>
    public bool SaveOnBattery { get; set; } = true;
    /// <summary>What to go back to with the charger. Set only while the laptop saves its battery.</summary>
    public PerformanceProfile? ProfileBeforeBattery { get; set; }
    public BeforeBattery? BeforeBattery { get; set; }
    /// <summary>The rate of the panel before the battery mode made it calm. Null when it was not changed.</summary>
    public int? HertzBefore { get; set; }
    /// <summary>This program took the power of the NVIDIA card away.</summary>
    public bool IsCardOff { get; set; }
    /// <summary>The user chose the battery mode while the panel was on the card: its power goes after the restart.</summary>
    public bool IsCardOffWanted { get; set; }
    /// <summary>It went because the charger was unplugged, so it comes back with the charger.</summary>
    public bool IsCardOffForBattery { get; set; }
    public bool WarnAboutCharge { get; set; } = true;
    /// <summary>Connect the external monitor anew after a sleep, or it may stay black.</summary>
    public bool RenewMonitor { get; set; } = true;

    public List<FanCurvePoint> CustomFanCurve { get; set; } = new()
    {
        new FanCurvePoint(40, 25),
        new FanCurvePoint(55, 40),
        new FanCurvePoint(68, 60),
        new FanCurvePoint(80, 80),
        new FanCurvePoint(90, 100)
    };

    public string LastRgbHex { get; set; } = "#00D4FF";
    public int LastRgbBrightness { get; set; } = 80;
    public RgbEffectMode LastRgbEffect { get; set; } = RgbEffectMode.Static;
    public Dictionary<RgbEffectMode, LightSpeed> LightSpeeds { get; set; } = new();
    /// <summary>Effects the user has changed: colours, width, edges, background and direction.</summary>
    public Dictionary<RgbEffectMode, LightLook> LightLooks { get; set; } = new();

    /// <summary>What was last applied to each lighting zone, to bring it back after a restart or a reconnect.</summary>
    public Dictionary<string, LightState> LightZones { get; set; } = new();

    /// <summary>Everything is dark. The colours stay remembered for when the light comes back.</summary>
    public bool AreLightsOff { get; set; }
    /// <summary>Devices switched off one by one.</summary>
    public List<string> DarkZones { get; set; } = new();

    /// <summary>In the order the user wants them; the first one that is connected is used.</summary>
    public List<QueuedSound> SoundOutputs { get; set; } = new();
    public List<QueuedSound> SoundMicrophones { get; set; } = new();
    /// <summary>Programs get the microphone without noise.</summary>
    public bool CleanVoice { get; set; }
    /// <summary>A soft sound in the headphones that covers the noise around, and its level from 0 to 100.</summary>
    public bool CalmSound { get; set; }
    public int CalmLevel { get; set; } = 35;
    public CalmKind CalmKind { get; set; } = CalmKind.Balanced;
    /// <summary>Steps back quietly while music, video or a game plays.</summary>
    public bool CalmDuckWithMedia { get; set; } = true;

    public string SelectedAudioEqPreset { get; set; } = "flat";
    public double[] CustomEqGains { get; set; } = new double[10];

    /// <summary>For each profile of the ROG keyboard: the key and the action it was given.</summary>
    public Dictionary<int, Dictionary<int, int>> KeyActions { get; set; } = new();

    public int HeadsetSidetone { get; set; }
    public int HeadsetAutoOff { get; set; } = 30;
    public bool HeadsetVolumeLimit { get; set; }
    /// <summary>The light of the muted microphone, from 0 to 3. The headset does not tell it.</summary>
    public int HeadsetMuteLight { get; set; } = 3;
    public Dictionary<string, bool> EnabledPlugins { get; set; } = new();
}

/// <summary>A place in the queue of sound devices. The name finds the device again when Windows gives it another number.</summary>
public sealed record QueuedSound(string Id, string Name);

/// <summary>Psychoacoustic masking soundscapes for headphones, inspired by Apple Background Sounds.</summary>
public enum CalmKind { Balanced, Dark, Bright, Rain, Ocean, Stream }

/// <summary>What Windows had set before the battery had to last. Kept in the settings, so it survives a crash.</summary>
public sealed record BeforeBattery(int? Hertz, Guid? Overlay, uint? Boost, uint? SaverFrom, Guid? Scheme = null);

public sealed record LightState(string Hex, int Brightness, RgbEffectMode Effect)
{
    public LightSpeed Speed { get; init; }
    /// <summary>Null for an effect as it comes.</summary>
    public LightLook? Look { get; init; }

    /// <summary>For a device whose own controller knows only one colour: the first one of the set.</summary>
    public LightState Plain() => this with { Hex = LightLook.Split(Look?.Palette ?? LightLook.For(Effect).Palette, Hex)[0].Hex, Speed = default, Look = null };
}
