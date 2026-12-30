using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using OmniControl.App.ViewModels;
using OmniControl.Core.Services;
using OmniControl.Plugins.Gigabyte;

namespace OmniControl.Tests.Reliability;

internal static class Sandbox
{
    /// <summary>Before any test: nothing is ever written to the settings of the user.</summary>
    [ModuleInitializer]
    internal static void Isolate() => SettingsService.OtherFolder = Folder();

    public static string Folder() => Directory.CreateTempSubdirectory("OmniControl.Tests.").FullName;

    /// <summary>
    /// The model of the window without its constructor, which would list the real USB devices. Its plain containers are made
    /// here, everything that touches the computer is given by the test.
    /// </summary>
    public static MainViewModel Window(params (string Field, object Value)[] parts)
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        foreach (var field in Fields)
        {
            var type = field.FieldType;
            if (type == typeof(SemaphoreSlim)) field.SetValue(vm, new SemaphoreSlim(1, 1));
            else if (type == typeof(string)) field.SetValue(vm, "");
            else if (type.IsClass && !type.IsAbstract && (typeof(IEnumerable).IsAssignableFrom(type) || type.Name == "HardwareSnapshot") && type.GetConstructor(Type.EmptyTypes) != null)
                field.SetValue(vm, Activator.CreateInstance(type));
        }
        foreach (var (name, value) in parts) Field(name).SetValue(vm, value);
        return vm;
    }

    public static void Set(MainViewModel vm, string field, object? value) => Field(field).SetValue(vm, value);

    private static readonly FieldInfo[] Fields = typeof(MainViewModel).GetFields(BindingFlags.NonPublic | BindingFlags.Instance);
    public static FieldInfo Field(string name) => Fields.Single(f => f.Name == name || f.Name == $"<{name}>k__BackingField");
}

/// <summary>
/// The fan controller of an AORUS 16X as it was recorded: a table of fifteen steps, a fixed speed, and the switches between them.
/// It goes on by itself when the program is gone, which is the very thing to be tested.
/// </summary>
internal sealed class FakeLaptop : ILaptopBus
{
    private static readonly (byte, byte)[] Factory = { (0, 57), (50, 68), (53, 80), (56, 91), (59, 103), (62, 114), (65, 125), (68, 137), (71, 148), (74, 160), (77, 171), (80, 183), (83, 194), (86, 206), (89, 229) };
    private readonly object _gate = new();
    public (byte Temperature, byte Speed)[] Table { get; } = Factory.ToArray();
    public byte FixedSpeed { get; private set; } = 57;
    public bool IsFixed { get; private set; }
    public bool IsStep { get; private set; }
    public bool IsMost { get; private set; }
    public Dictionary<string, int?> Sensors { get; } = new() { ["getCpuTemp"] = 55, ["getGpuTemp1"] = 45, ["getRpm1"] = 16647, ["getRpm2"] = 6408, ["GetCPUFanDuty"] = 57, ["GetGPUFanDuty"] = 57 };
    public List<string> Commands { get; } = new();
    /// <summary>The process is ended after so many commands: nothing after them ever arrives.</summary>
    public int DiesAfter { get; set; } = int.MaxValue;
    public bool RefusesTable { get; set; }
    /// <summary>Told when the power of the NVIDIA card is switched.</summary>
    public Action<bool>? CardPower { get; set; }
    /// <summary>Lets the other callers in between, as the real, slow bus does.</summary>
    public bool Yields { get; set; }

    public BiosGuard Guard { get; }
    public bool IsHardwarePresent => true;
    public bool IsConnected => true;
    public string LastError => "";
    public bool ProbeAndConnect() => true;
    public void Dispose() { }

    public FakeLaptop(BiosGuard? guard = null) => Guard = guard ?? new BiosGuard(Path.Combine(Sandbox.Folder(), "guard.json"));

    /// <summary>What the fans do at a temperature, in percent.</summary>
    public double At(int temperature)
    {
        byte raw = IsFixed ? FixedSpeed : IsMost ? (byte)229 : (IsStep ? Table : Factory).Where(t => t.Item1 <= temperature).Select(t => t.Item2).LastOrDefault();
        return raw * 100 / FanTable.FullSpeed;
    }

    public async Task<int?> GetScalarAsync(string methodName, CancellationToken ct = default)
    {
        await WaitAsync();
        return methodName switch
        {
            "GetStepFanStatus" => IsStep ? 1 : 0,
            "GetFixedFanStatus" => IsFixed ? 1 : 0,
            "GetAutoFanStatus" => IsMost ? 1 : 0,
            _ => Sensors.GetValueOrDefault(methodName)
        };
    }

    public async Task<(byte Temperature, byte Speed)?> GetFanStepAsync(byte index, CancellationToken ct = default) { await WaitAsync(); return Table[index]; }
    public Task<(bool Ok, byte R, byte G, byte B, byte Level, byte Status)> GetLightBarAsync(byte index = 0, CancellationToken ct = default) => Task.FromResult((false, (byte)0, (byte)0, (byte)0, (byte)0, (byte)0));
    public Task<bool> InvokeSetByteAsync(string methodName, byte value, CancellationToken ct = default) => InvokeSetNamedAsync(methodName, new() { ["Data"] = value }, ct);

    public async Task<bool> InvokeSetNamedAsync(string methodName, Dictionary<string, object> args, CancellationToken ct = default)
    {
        if (!Guard.MaySend(methodName)) return false;
        await WaitAsync();
        lock (_gate)
        {
            if (Commands.Count >= DiesAfter) return Never;
            Commands.Add(methodName);
            byte data = args.TryGetValue("Data", out var d) ? (byte)d : (byte)0;
            switch (methodName)
            {
                case "SetFanIndexValue": if (!RefusesTable) Table[(byte)args["Index"]] = ((byte)args["Temperture"], (byte)args["Value"]); break;
                case "SetFixedFanSpeed": FixedSpeed = data; break;
                case "SetFixedFanStatus": IsFixed = data == 1; break;
                case "SetStepFanStatus": IsStep = data == 1; break;
                case "SetAutoFanStatus": IsMost = data == 1; break;
                case "SetPEG2orSG2": Sensors["GetPEG2orSG2"] = data; break;
                case "SetNvPowerConfig": CardPower?.Invoke(data == 4); break;
            }
            return true;
        }
    }

    private bool Never => throw new ProcessEnded();
    private async Task WaitAsync()
    {
        if (Commands.Count >= DiesAfter) throw new ProcessEnded();
        if (Yields) await Task.Yield();
    }

    /// <summary>Stands for the end of the process: no code of the program runs after it.</summary>
    public sealed class ProcessEnded : Exception;
}
