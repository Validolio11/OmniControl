using System.ComponentModel;
using System.Diagnostics;
using OmniControl.Core.Services;

namespace OmniControl.Plugins.HardwareGeneric;

/// <summary>What Windows knows of the NVIDIA card and what has to happen around its power. Apart, so that tests need no hardware.</summary>
public interface INvidiaCard
{
    bool IsPresent { get; }
    /// <summary>A picture comes from the card, on the panel or on a monitor. Null when it cannot be told.</summary>
    bool? HoldsScreen { get; }
    /// <summary>Programs that use the card now. Null when it cannot be told.</summary>
    Task<IReadOnlyList<string>?> UsersAsync();
    /// <summary>The helper of the card that shares power with the processor. Without its card it only reports errors.</summary>
    Task SetHelperAsync(bool on);
    Task FindDevicesAsync();
    bool Restart();
}

public sealed class NvidiaCard : INvidiaCard
{
    private const string Helper = @"ACPI\NVDA0820\NPCF";

    public bool IsPresent => DeviceNode.HasNvidia();
    public bool? HoldsScreen => LongBattery.IsAnyScreenOnNvidia();

    public async Task<IReadOnlyList<string>?> UsersAsync()
    {
        string smi = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(smi))
        {
            string legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe");
            if (File.Exists(legacy)) smi = legacy;
        }
        var (code, text) = await RunAsync(smi, "--query-compute-apps=name --format=csv,noheader");
        return code == 0 ? Names(text) : null;
    }

    public static IReadOnlyList<string> Names(string list) => list.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        // In brackets nvidia-smi says that it may not or cannot tell the name; somebody is there all the same.
        .Select(path => path[0] == '[' ? "невідома програма" : Path.GetFileNameWithoutExtension(path)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    public Task SetHelperAsync(bool on) => RunAsync("pnputil.exe", $"/{(on ? "enable" : "disable")}-device \"{Helper}\"");
    public Task FindDevicesAsync() => RunAsync("pnputil.exe", "/scan-devices");

    /// <summary>At once, but without force: a program with unsaved work still asks, and the user can stay.</summary>
    public bool Restart()
    {
        try { using var _ = Process.Start(Hidden("shutdown.exe", "/r /t 0")); return true; }
        catch (Win32Exception) { return false; }
    }

    private static ProcessStartInfo Hidden(string file, string arguments)
        => new(Path.IsPathRooted(file) ? file : Path.Combine(Environment.SystemDirectory, file), arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };

    private static async Task<(int Code, string Text)> RunAsync(string file, string arguments)
    {
        try
        {
            using var process = Process.Start(Hidden(file, arguments))!;
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try
            {
                string text = await process.StandardOutput.ReadToEndAsync(limit.Token);
                await process.WaitForExitAsync(limit.Token);
                return (process.ExitCode, text);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
                return (-1, "");
            }
        }
        catch (Win32Exception) { return (-1, ""); }
    }
}
