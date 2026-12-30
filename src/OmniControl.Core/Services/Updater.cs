using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OmniControl.Core.Services;

public sealed record NewVersion(Version Version, string Notes, string SetupUrl, string SignatureUrl, long Size);

/// <summary>
/// New versions from the releases on GitHub. The program runs with administrator rights and installs them without a question, so
/// a file is trusted only for its signature: the key for it is not on GitHub, and a stolen account is not enough to replace it.
/// Nothing about the computer is sent.
/// </summary>
public sealed class Updater(HttpMessageHandler? net = null, string? publicKey = null) : IDisposable
{
    public const string Page = "https://github.com/Validolio11/OmniControl/releases/latest";
    private const string Question = "https://api.github.com/repos/Validolio11/OmniControl/releases/latest";
    private const string Files = "https://github.com/Validolio11/OmniControl/releases/download/";
    /// <summary>ECDSA P-256. Its other half stays with the author, see tools/Signer.</summary>
    internal const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEtP8R4eBHYeVOi34uOBtSbFzMx4zORtwpqc/8zj/nO1ks2mdrMmVkUzBFSHgawXLIsOF2JP2oPqsExSxuGaWrTQ==";
    private const long Largest = 400L << 20;

    private readonly HttpClient _http = Client(net);

    private static HttpClient Client(HttpMessageHandler? net)
    {
        var http = net == null ? new HttpClient() : new HttpClient(net);
        http.Timeout = Timeout.InfiniteTimeSpan;
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OmniControl", "1"));
        return http;
    }

    /// <summary>The newest version, or null when the present one is not older. Fails with the exceptions of the net.</summary>
    public async Task<NewVersion?> CheckAsync(Version present, CancellationToken stop = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        return Parse(await _http.GetStringAsync(Question, limit.Token)) is { } found && Whole(found.Version) > Whole(present) ? found : null;
    }

    /// <summary>1.33 and 1.33.0.0 are the same version.</summary>
    private static Version Whole(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    public static NewVersion? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement is not { ValueKind: JsonValueKind.Object } root) return null;
        static string Text(JsonElement of, string name) => of.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        static bool Is(JsonElement of, string name) => of.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        if (Is(root, "draft") || Is(root, "prerelease") || !Version.TryParse(Text(root, "tag_name").TrimStart('v', 'V'), out var version) || version.Build < 0) return null;
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;

        string setup = SetupName(version), setupUrl = "", signatureUrl = "";
        long size = 0;
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object || Text(asset, "browser_download_url") is not { Length: > 0 } url || !url.StartsWith(Files, StringComparison.Ordinal)) continue;
            if (Text(asset, "name") == setup) (setupUrl, size) = (url, asset.TryGetProperty("size", out var s) && s.TryGetInt64(out long n) ? n : 0);
            else if (Text(asset, "name") == setup + ".sig") signatureUrl = url;
        }
        return setupUrl.Length > 0 && signatureUrl.Length > 0 && size is > 0 and <= Largest ? new(version, Text(root, "body"), setupUrl, signatureUrl, size) : null;
    }

    public static string SetupName(Version version) => $"OmniControl-Setup-{version}.exe";

    /// <summary>Downloads the installer into a folder only administrators can write to. Throws unless it is genuine and whole.</summary>
    public async Task<string> DownloadAsync(NewVersion update, string folder, IProgress<int>? progress = null, CancellationToken stop = default)
    {
        Directory.CreateDirectory(folder);
        // Only one is kept: what was left from the last time is of no use.
        foreach (var old in Directory.GetFiles(folder, "OmniControl-Setup-*.exe")) try { File.Delete(old); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        string file = Path.Combine(folder, SetupName(update.Version));
        try
        {
            string signature;
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(30));
                signature = (await _http.GetStringAsync(update.SignatureUrl, limit.Token)).Trim();
            }
            HttpResponseMessage response;
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                connect.CancelAfter(TimeSpan.FromSeconds(30));
                response = await _http.GetAsync(update.SetupUrl, HttpCompletionOption.ResponseHeadersRead, connect.Token);
            }
            using (response)
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(stop);
                await using var target = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
                var buffer = new byte[1 << 17];
                long have = 0;
                while (true)
                {
                    using var quiet = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    quiet.CancelAfter(TimeSpan.FromSeconds(60)); // a silent connection must not hang for ever
                    int read = await source.ReadAsync(buffer, quiet.Token);
                    if (read == 0) break;
                    have += read;
                    if (have > update.Size) throw new IOException("Файл більший, ніж оголошено");
                    await target.WriteAsync(buffer.AsMemory(0, read), stop);
                    progress?.Report((int)(have * 100 / update.Size));
                }
                if (have != update.Size) throw new IOException("Файл завантажено не повністю");
            }
            if (!await Task.Run(() => IsGenuine(file, update.Version, signature, publicKey ?? PublicKey), stop)) throw new CryptographicException("Підпис оновлення не збігається");
            return file;
        }
        catch
        {
            try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>What is signed: the version together with the file, so an old installer cannot be passed off as a new one.</summary>
    public static byte[] Statement(string file, Version version)
    {
        using var stream = File.OpenRead(file);
        return Encoding.ASCII.GetBytes($"OmniControl {version}\n{Convert.ToHexString(SHA256.HashData(stream))}\n");
    }

    public static bool IsGenuine(string file, Version version, string signature, string publicKey)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return key.VerifyData(Statement(file, version), Convert.FromBase64String(signature), HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or IOException or ArgumentException) { return false; }
    }

    public void Dispose() => _http.Dispose();
}
