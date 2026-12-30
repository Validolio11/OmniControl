using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Xml.Linq;
using OmniControl.Core.Models;
using OmniControl.Core.Services;

namespace OmniControl.Plugins.Drivers;

/// <summary>
/// Newest Game Ready driver from NVIDIA itself: Windows Update gets it months later.
/// Only the model of the graphics card is sent.
/// </summary>
public static class NvidiaDriver
{
    private const string Products = "https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3";
    private const string Lookup = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php";

    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static async Task<IReadOnlyList<AvailableUpdateInfo>> CheckAsync(CancellationToken stop)
    {
        var (installed, name) = await Task.Run(() => (Installed(out var card), card), stop);
        return await CheckAsync(Http, installed, name, stop);
    }

    /// <summary>The same with a given card and connection, so that tests need neither.</summary>
    internal static async Task<IReadOnlyList<AvailableUpdateInfo>> CheckAsync(HttpClient http, Version? installed, string? name, CancellationToken stop)
    {
        if (installed == null || name == null) return Array.Empty<AvailableUpdateInfo>();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        if (FindProduct(await http.GetStringAsync(Products, limit.Token), name) is not var (series, product)) return Array.Empty<AvailableUpdateInfo>();

        int system = Environment.OSVersion.Version.Build >= 22000 ? 135 : 57;
        var answer = await http.GetStringAsync(
            $"{Lookup}?func=DriverManualLookup&psfid={series}&pfid={product}&osID={system}&languageCode=1033&beta=0&isWHQL=1&dltype=-1&dch=1&upCRD=0&sort1=0&numberOfResults=1", limit.Token);
        return ParseAnswer(answer) is { } update && Version.Parse(update.Version) > installed ? new[] { update } : Array.Empty<AvailableUpdateInfo>();
    }

    private static Version? Installed(out string? card)
    {
        var node = DeviceNode.Present().FirstOrDefault(n =>
            n.Id.StartsWith(@"PCI\VEN_10DE", StringComparison.OrdinalIgnoreCase) && n.Text(DeviceProperty.Class) == "Display");
        card = node?.Name;
        return InstalledVersion(node?.Text(DeviceProperty.DriverVersion));
    }

    /// <summary>Windows shows 32.0.16.2147 for the driver that NVIDIA calls 621.47.</summary>
    public static Version? InstalledVersion(string? windowsVersion)
    {
        // The last digit of the third part and all four of the last one. Windows leaves out the zeros in front: 12 stands for 0012.
        if (!Version.TryParse(windowsVersion, out var parts) || parts.Revision is < 0 or > 9999) return null;
        string digits = $"{parts.Build % 10}{parts.Revision:D4}";
        return Version.Parse($"{digits[..3]}.{digits[3..]}");
    }

    public static (string Series, string Product)? FindProduct(string xml, string cardName)
    {
        string wanted = cardName.Replace("NVIDIA", "", StringComparison.OrdinalIgnoreCase).Trim();
        var found = XDocument.Parse(xml).Descendants("LookupValue").FirstOrDefault(v => string.Equals(v.Element("Name")?.Value.Trim(), wanted, StringComparison.OrdinalIgnoreCase));
        return found?.Attribute("ParentID")?.Value is { } series && found.Element("Value")?.Value is { } product
            && int.TryParse(series, out _) && int.TryParse(product, out _) ? (series, product) : null;
    }

    public static AvailableUpdateInfo? ParseAnswer(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty("IDS", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0
            || list[0] is not { ValueKind: JsonValueKind.Object } first || !first.TryGetProperty("downloadInfo", out var info) || info.ValueKind != JsonValueKind.Object) return null;
        string Text(string key) => info.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? Uri.UnescapeDataString(value.GetString() ?? "") : "";
        string version = Text("Version"), url = Text("DownloadURL");
        return Version.TryParse(version, out _) && IsNvidia(url)
            ? new AvailableUpdateInfo
            {
                Id = "nvidia",
                Title = $"{Text("Name")} {version}",
                Source = "NVIDIA",
                Version = version,
                SizeText = Text("DownloadURLFileSize").Replace("GB", "ГБ").Replace("MB", "МБ"),
                Description = $"NVIDIA, {Text("ReleaseDateTime")}",
                CanAutoInstall = true,
                DownloadUrl = url
            }
            : null;
    }

    public static bool IsNvidia(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host.EndsWith(".nvidia.com", StringComparison.OrdinalIgnoreCase);

    public static async Task<(bool Success, string Message)> InstallAsync(AvailableUpdateInfo update, IProgress<DriverProgress>? progress, CancellationToken stop)
    {
        if (update.DownloadUrl is not { } url || !IsNvidia(url)) return (false, "Невідоме джерело файлу");
        // The program runs as administrator, so the file waits where other programs cannot replace it.
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OmniControl", "Drivers");
        string file = Path.Combine(folder, $"nvidia-{update.Version}.exe"), part = file + ".part";
        try
        {
            Directory.CreateDirectory(folder);
            if (!File.Exists(file))
            {
                await DownloadAsync(url, part, progress, stop);
                File.Move(part, file, overwrite: true);
            }
            progress?.Report(new DriverProgress("Перевірка підпису"));
            if (!await Task.Run(() => IsSignedByNvidia(file), stop))
            {
                File.Delete(file);
                return (false, "Файл не підписаний NVIDIA, його видалено");
            }

            progress?.Report(new DriverProgress("Відкрито інсталятор NVIDIA"));
            using var setup = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            if (setup == null) return (false, "Інсталятор не відкрився");
            await setup.WaitForExitAsync(stop);
            // Ask Windows, not the installer: it may still be working in another process.
            if (await Task.Run(() => Installed(out _), stop) is not { } now || !Version.TryParse(update.Version, out var targetVersion) || now < targetVersion)
                return (false, "Драйвер ще не оновлено. Завершіть встановлення у вікні NVIDIA.");
            // Best-effort cleanup: a locked file must not report a finished install as failed.
            try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return (true, "Встановлено");
        }
        catch (OperationCanceledException) { return (false, "Скасовано"); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return (false, ex.Message); }
    }

    /// <summary>Continues a file that was not finished last time.</summary>
    public static async Task DownloadAsync(string url, string part, IProgress<DriverProgress>? progress, CancellationToken stop)
    {
        long have = File.Exists(part) ? new FileInfo(part).Length : 0;
        HttpResponseMessage response;
        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (have > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
            using var connect = CancellationTokenSource.CreateLinkedTokenSource(stop);
            connect.CancelAfter(TimeSpan.FromSeconds(30));
            response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, connect.Token);
            if (have > 0 && response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                bool isWhole = response.Content.Headers.ContentRange?.Length == have;
                response.Dispose();
                if (isWhole) return;
                have = 0;
                continue;
            }
            break;
        }
        using (response)
        {
            response.EnsureSuccessStatusCode();
            bool resumed = response.StatusCode == System.Net.HttpStatusCode.PartialContent;
            if (!resumed) have = 0;
            long? total = response.Content.Headers.ContentLength + have;

            await using var source = await response.Content.ReadAsStreamAsync(stop);
            await using var target = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write);
            var buffer = new byte[1 << 17];
            int shown = -1;
            while (true)
            {
                // A silent connection must not hang for ever.
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(stop);
                quiet.CancelAfter(TimeSpan.FromSeconds(60));
                int read;
                try { read = await source.ReadAsync(buffer, quiet.Token); }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException("З’єднання перервалося. Натисніть ще раз, щоб продовжити."); }
                if (read == 0) break;
                await target.WriteAsync(buffer.AsMemory(0, read), stop);
                have += read;
                int percent = total > 0 ? (int)(have * 100 / total.Value) : 0;
                if (percent == shown) continue;
                shown = percent;
                progress?.Report(new DriverProgress("Завантаження", percent));
            }
            if (total > 0 && have != total) throw new IOException("Файл завантажено не повністю");
        }
    }

    // ===== Signature =====

    public static bool IsSignedByNvidia(string file)
    {
        if (!HasValidSignature(file)) return false;
        try
        {
#pragma warning disable SYSLIB0057 // the replacement cannot read the signer of a program
            using var raw = X509Certificate.CreateFromSignedFile(file);
            using var signer = new X509Certificate2(raw);
#pragma warning restore SYSLIB0057
            return signer.GetNameInfo(X509NameType.SimpleName, false).StartsWith("NVIDIA Corporation", StringComparison.OrdinalIgnoreCase);
        }
        catch (System.Security.Cryptography.CryptographicException) { return false; }
    }

    public static bool HasValidSignature(string file)
    {
        var info = new TrustFile { Size = Marshal.SizeOf<TrustFile>(), Path = file };
        IntPtr at = Marshal.AllocHGlobal(info.Size);
        try
        {
            Marshal.StructureToPtr(info, at, false);
            var data = new TrustData { Size = Marshal.SizeOf<TrustData>(), NoUi = 2, UnionChoice = 1, File = at, StateAction = 0 };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            return WinVerifyTrust(new IntPtr(-1), ref action, ref data) == 0;
        }
        finally
        {
            Marshal.DestroyStructure<TrustFile>(at);
            Marshal.FreeHGlobal(at);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrustFile { public int Size; [MarshalAs(UnmanagedType.LPWStr)] public string Path; public IntPtr Handle, Subject; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public int Size;
        public IntPtr PolicyCallback, SipClient;
        public int NoUi, Revocation, UnionChoice;
        public IntPtr File;
        public int StateAction;
        public IntPtr State, Url;
        public int ProviderFlags, UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
}
