using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using OmniControl.App.ViewModels;
using OmniControl.Core.Services;
using Xunit;

namespace OmniControl.Tests.Reliability;

/// <summary>Updates from a GitHub that exists only here, signed with a key made for the test.</summary>
public class UpdaterTests : IDisposable
{
    private const string Files = "https://github.com/Validolio11/OmniControl/releases/download/v9.1.0/";
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _folder = Path.Combine(Sandbox.Folder(), "update");
    private readonly byte[] _setup = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7)).ToArray();
    private readonly Dictionary<string, Func<HttpResponseMessage>> _net = new();
    private string Public => Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());
    public void Dispose() => _key.Dispose();

    private sealed class Net(Dictionary<string, Func<HttpResponseMessage>> pages) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            // Nothing about the computer goes out.
            Assert.Equal("OmniControl/1", request.Headers.UserAgent.ToString());
            return Task.FromResult(pages.TryGetValue(request.RequestUri!.AbsoluteUri, out var page) ? page() : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private Updater Updater() => new(new Net(_net), Public);

    private string Sign(byte[] file, string version, ECDsa? key = null)
    {
        string at = Path.Combine(Sandbox.Folder(), "x"); File.WriteAllBytes(at, file);
        return Convert.ToBase64String((key ?? _key).SignData(Core.Services.Updater.Statement(at, Version.Parse(version)), HashAlgorithmName.SHA256));
    }

    private static string Release(string tag = "v9.1.0", long size = 300_000, string files = Files, bool draft = false, bool pre = false, string version = "9.1.0") => JsonSerializer.Serialize(new
    {
        tag_name = tag, draft, prerelease = pre, body = "notes",
        assets = new object[] { new { name = "readme.txt", size = 3, browser_download_url = files + "readme.txt" }, new { name = $"OmniControl-Setup-{version}.exe", size, browser_download_url = files + "setup" }, new { name = $"OmniControl-Setup-{version}.exe.sig", size = 96, browser_download_url = files + "sig" } }
    });

    private void Serve(string release, byte[]? setup = null, string? signature = null)
    {
        _net["https://api.github.com/repos/Validolio11/OmniControl/releases/latest"] = () => new(HttpStatusCode.OK) { Content = new StringContent(release) };
        _net[Files + "setup"] = () => new(HttpStatusCode.OK) { Content = new ByteArrayContent(setup ?? _setup) };
        _net[Files + "sig"] = () => new(HttpStatusCode.OK) { Content = new StringContent((signature ?? Sign(_setup, "9.1.0")) + "\n") };
    }

    [Theory]
    [InlineData("9.0.9", true)] [InlineData("9.1.0", false)] [InlineData("9.1.0.0", false)] [InlineData("9.1", false)] [InlineData("9.2.0", false)] [InlineData("10.0.0", false)]
    public async Task OnlyANewerVersionIsOffered(string present, bool isOffered)
    {
        Serve(Release());
        Assert.Equal(isOffered, await Updater().CheckAsync(Version.Parse(present)) != null);
    }

    public static TheoryData<string> Useless => new()
    {
        "[]", "{}", "null", """{"tag_name":5}""", Release(draft: true), Release(pre: true), Release(tag: "latest"), Release(tag: "v9"), Release(size: 0), Release(size: 1L << 40),
        Release(files: "https://github.com/somebody/OmniControl/releases/download/v9.1.0/"), Release(files: "http://github.com/Validolio11/OmniControl/releases/download/v9.1.0/"), Release(version: "9.0.0"), """{"tag_name":"v9.1.0","assets":[null,4,{}]}"""
    };

    [Theory, MemberData(nameof(Useless))]
    public void AReleaseThatIsNotWholeOrNotOursIsNone(string json) => Assert.Null(Core.Services.Updater.Parse(json));

    [Fact]
    public async Task AGenuineInstallerIsDownloadedAndOnlyItIsKept()
    {
        Serve(Release());
        Directory.CreateDirectory(_folder); File.WriteAllText(Path.Combine(_folder, "OmniControl-Setup-8.0.0.exe"), "old");
        var updater = Updater();
        int last = 0;
        string file = await updater.DownloadAsync((await updater.CheckAsync(new(1, 0, 0)))!, _folder, new Direct(p => last = p));
        Assert.Equal(_setup, File.ReadAllBytes(file));
        Assert.Equal(new[] { file }, Directory.GetFiles(_folder));
        Assert.Equal(100, last);
    }
    private sealed class Direct(Action<int> tell) : IProgress<int> { public void Report(int value) => tell(value); }

    [Theory]
    [InlineData("changed file")] [InlineData("another key")] [InlineData("signature of an older version")] [InlineData("no signature")] [InlineData("garbage")] [InlineData("cut short")] [InlineData("longer")]
    public async Task AnythingElseIsRefusedAndDeleted(string what)
    {
        var changed = _setup.ToArray(); changed[1234] ^= 1;
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        switch (what)
        {
            case "changed file": Serve(Release(), changed); break;
            case "another key": Serve(Release(), signature: Sign(_setup, "9.1.0", other)); break;
            case "signature of an older version": Serve(Release(), signature: Sign(_setup, "9.0.0")); break;
            case "no signature": Serve(Release()); _net.Remove(Files + "sig"); break;
            case "garbage": Serve(Release(), signature: "<html>"); break;
            case "cut short": Serve(Release(), _setup[..1000]); break;
            case "longer": Serve(Release(), _setup.Concat(_setup).ToArray()); break;
        }
        var updater = Updater();
        var update = (await updater.CheckAsync(new(1, 0, 0)))!;
        await Assert.ThrowsAnyAsync<Exception>(() => updater.DownloadAsync(update, _folder));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void TheKeyInTheProgramIsAWholeOne()
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(Core.Services.Updater.PublicKey), out _);
        Assert.Equal(256, key.KeySize);
        Assert.ThrowsAny<CryptographicException>(() => key.ExportPkcs8PrivateKey());
    }

    [Fact]
    public void OnlyTheInstalledCopyUpdatesItself()
    {
        Assert.Null(MainViewModel.InstallFolder(@"D:\Tools\app\OmniControl.exe"));
        Assert.Null(MainViewModel.InstallFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Nowhere", "app", "OmniControl.exe")));
        Assert.Null(MainViewModel.InstallFolder(null));
    }

    // ===== The page of settings =====

    private MainViewModel Page(bool isAutomatic, List<string> opened)
    {
        var settings = new SettingsService();
        settings.Current.UpdateAutomatically = isAutomatic;
        return Sandbox.Window(("_settingsService", settings), ("_updater", Updater()), ("OpenLink", new RelayCommand(p => opened.Add($"{p}"))));
    }

    [Fact]
    public async Task Page_FindsAVersionAndLeadsToTheInstallerWhenItCannotInstall()
    {
        Serve(Release(tag: "v99.0.0", version: "99.0.0"));
        var opened = new List<string>(); var told = new List<string>();
        var vm = Page(isAutomatic: true, opened);
        vm.Notice += (title, _, scene) => told.Add($"{title}|{scene}");
        await vm.CheckForUpdateAsync();
        Assert.Equal((UpdateStep.Found, "Є версія 99.0.0", "Оновити", true), (vm.UpdateStep, vm.UpdateText, vm.UpdateButton, vm.CanPressUpdate));
        Assert.Equal(new[] { "Є нова версія|settings" }, told);
        await vm.PressUpdateAsync();
        Assert.Equal(new[] { Core.Services.Updater.Page }, opened);
    }

    [Theory]
    [InlineData(false, UpdateStep.Newest)] [InlineData(true, UpdateStep.Failed)]
    public async Task Page_WithoutTheNetOnlyAQuestionIsAnswered(bool isAsked, UpdateStep step)
    {
        var vm = Page(isAutomatic: true, new());
        await vm.CheckForUpdateAsync(isAsked);
        Assert.Equal(step, vm.UpdateStep);
        Assert.True(vm.CanPressUpdate);
        Serve(Release(tag: "v1.0.0", version: "1.0.0"));
        await vm.PressUpdateAsync();
        Assert.Equal(UpdateStep.Newest, vm.UpdateStep);
        Assert.Contains("Найновіша", vm.UpdateText);
    }
}
