using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using OmniControl.App.ViewModels;
using OmniControl.Core.Models;
using OmniControl.Core.Plugins;
using OmniControl.Plugins.Drivers;
using Xunit;

namespace OmniControl.Tests.Reliability;

/// <summary>The driver page with answers written here. No test opens a connection or asks Windows Update.</summary>
public class DriverScannerTests
{
    // ===== Versions and dates =====

    [Theory]
    [InlineData("32.0.16.2147", "621.47")]
    [InlineData("31.0.15.3699", "536.99")]
    [InlineData("27.21.14.5671", "456.71")]
    [InlineData("32.0.15.6070", "560.70")]
    [InlineData("32.0.16.0012", "600.12")] // written with its zeros
    [InlineData("32.0.16.12", "600.12")]   // the same number as Windows shows it
    [InlineData("30.0.15.107", "501.07")]
    [InlineData("", null)] [InlineData(null, null)] [InlineData("garbage", null)] [InlineData("1.2", null)] [InlineData("a.b.c.d", null)] [InlineData("32.0.16", null)] [InlineData("....", null)]
    public void Nvidia_VersionOfWindowsBecomesTheOneOfNvidia(string? windows, string? nvidia)
        => Assert.Equal(nvidia == null ? null : Version.Parse(nvidia), NvidiaDriver.InstalledVersion(windows));

    [Theory]
    [InlineData("Microsoft", "10.0.26100.1", "2006-06-21", false)] // the date of everything that comes with Windows
    [InlineData("Microsoft Corporation", "10.0.19041.3636", "2006-06-21", false)]
    [InlineData("INTEL", "10.1.45.9", "1968-07-18", false)]         // Intel's own date for chipset files that never age
    [InlineData("NVIDIA", "31.0.15.3699", "2019-01-01", true)]
    [InlineData("Realtek", "6.0.9999.1", null, false)]
    public void OldDriver_IsToldFromOneWithADateOnPurpose(string maker, string version, string? date, bool isOld)
        => Assert.Equal(isOld, new DriverItemInfo { Manufacturer = maker, DriverVersion = version, DriverDate = date == null ? null : DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture) }.IsOutdatedHint);

    // ===== Answers from the net =====

    private sealed class Net(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) { Calls++; return answer(request, stop); }
    }
    private static Task<HttpResponseMessage> Text(string body, HttpStatusCode code = HttpStatusCode.OK) => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
    private const string Products = """<LookupValueSearch><LookupValues><LookupValue ParentID="127"><Name>GeForce RTX 4070 Laptop GPU</Name><Value>1007</Value></LookupValue></LookupValues></LookupValueSearch>""";
    private static string Answer(string version, string url = "https://us.download.nvidia.com/Windows/x.exe")
        => JsonSerializer.Serialize(new { IDS = new[] { new { downloadInfo = new { Version = version, DownloadURL = url, Name = "GeForce%20Game%20Ready", ReleaseDateTime = "today", DownloadURLFileSize = "700 MB" } } } });
    private static Task<IReadOnlyList<AvailableUpdateInfo>> Ask(string answer, string installed = "621.47", CancellationToken stop = default)
        => NvidiaDriver.CheckAsync(new HttpClient(new Net((r, _) => Text(r.RequestUri!.Query.Contains("TypeID") ? Products : answer))), Version.Parse(installed), "NVIDIA GeForce RTX 4070 Laptop GPU", stop);

    [Theory]
    [InlineData("621.47", 0)] [InlineData("621.46", 0)] [InlineData("560.99", 0)] [InlineData("621.48", 1)] [InlineData("700.01", 1)]
    [InlineData("not a version", 0)] [InlineData("", 0)] [InlineData("621", 0)]
    public async Task Nvidia_OffersOnlyWhatIsNewer(string offered, int count) => Assert.Equal(count, (await Ask(Answer(offered))).Count);

    [Theory]
    [InlineData("http://us.download.nvidia.com/x.exe")] [InlineData("https://nvidia.com.evil.example/x.exe")] [InlineData("https://evilnvidia.com/x.exe")] [InlineData("file:///c:/x.exe")] [InlineData("")]
    public async Task Nvidia_AFileFromElsewhereIsNeverOffered(string url) => Assert.Empty(await Ask(Answer("999.99", url)));

    /// <summary>What the page of drivers knows how to survive.</summary>
    private static bool IsExpected(Exception e) => e is InvalidOperationException or HttpRequestException or OperationCanceledException or JsonException or System.Xml.XmlException;

    public static TheoryData<string> BrokenAnswers => new() { "", "<html><body>503</body></html>", "{", "null", "[]", "{}", """{"IDS":[]}""", """{"IDS":{}}""", """{"IDS":[{}]}""", """{"IDS":[{"downloadInfo":null}]}""", """{"IDS":[{"downloadInfo":{"Version":621}}]}""" };

    [Theory, MemberData(nameof(BrokenAnswers))]
    public async Task Nvidia_ABrokenAnswerIsNoUpdateOrAKnownFailure(string answer)
    {
        var error = await Record.ExceptionAsync(async () => Assert.Empty(await Ask(answer)));
        Assert.True(error == null || IsExpected(error), $"{error?.GetType().Name} gets past the page and ends the whole search with an error window");
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)] [InlineData(HttpStatusCode.ServiceUnavailable)] [InlineData(HttpStatusCode.NotFound)] [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task Nvidia_ARefusalIsAKnownFailure(HttpStatusCode code)
        => await Assert.ThrowsAsync<HttpRequestException>(() => NvidiaDriver.CheckAsync(new HttpClient(new Net((_, _) => Text("", code))), new Version(1, 0), "NVIDIA GeForce RTX 4070 Laptop GPU", default));

    [Fact]
    public async Task Nvidia_NoNetIsAKnownFailure()
        => await Assert.ThrowsAsync<HttpRequestException>(() => NvidiaDriver.CheckAsync(new HttpClient(new Net((_, _) => throw new HttpRequestException("no such host", new SocketException(11001)))), new Version(1, 0), "NVIDIA GeForce RTX 4070 Laptop GPU", default));

    [Fact]
    public async Task Nvidia_ASilentServerCanBeLeft()
    {
        using var stop = new CancellationTokenSource(150);
        var http = new HttpClient(new Net(async (_, s) => { await Task.Delay(Timeout.Infinite, s); throw new InvalidOperationException(); })) { Timeout = Timeout.InfiniteTimeSpan };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NvidiaDriver.CheckAsync(http, new Version(1, 0), "NVIDIA GeForce RTX 4070 Laptop GPU", stop.Token).WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Nvidia_WithoutACardNothingIsAsked()
    {
        var net = new Net((_, _) => Text(""));
        Assert.Empty(await NvidiaDriver.CheckAsync(new HttpClient(net), null, null, default));
        Assert.Equal(0, net.Calls);
    }

    // ===== The page =====

    private sealed class Drivers : IDriverUpdatePlugin
    {
        public Func<CancellationToken, Task<IReadOnlyList<AvailableUpdateInfo>>> Windows = _ => Some("WU 1", "WU 2"), Graphics = _ => Some("NVIDIA 700");
        public int Searches;
        /// <summary>As the real ones fail: in the task, not in the call.</summary>
        public static Task<IReadOnlyList<AvailableUpdateInfo>> Fails(Exception e) => Task.FromException<IReadOnlyList<AvailableUpdateInfo>>(e);
        public static Task<IReadOnlyList<AvailableUpdateInfo>> Some(params string[] titles) => Task.FromResult<IReadOnlyList<AvailableUpdateInfo>>(titles.Select(t => new AvailableUpdateInfo { Id = t, Title = t, CanAutoInstall = true }).ToList());
        public Task<IReadOnlyList<AvailableUpdateInfo>> CheckWindowsUpdatesAsync(IProgress<string>? progress = null, CancellationToken stop = default) { Interlocked.Increment(ref Searches); return Windows(stop); }
        public Task<IReadOnlyList<AvailableUpdateInfo>> CheckGraphicsDriverAsync(CancellationToken stop = default) => Graphics(stop);
        public Task<IReadOnlyList<DriverItemInfo>> ScanInstalledDriversAsync(CancellationToken stop = default) => Task.FromResult<IReadOnlyList<DriverItemInfo>>(new[] { new DriverItemInfo { DeviceName = "A" }, new DriverItemInfo { DeviceName = "B", HasProblem = true } });
        public Task<(bool Success, string Message)> InstallUpdateAsync(AvailableUpdateInfo update, IProgress<DriverProgress>? progress = null, CancellationToken stop = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AvailableUpdateInfo>> CheckWingetUpgradesAsync(CancellationToken stop = default) => Some();
        public Task<IReadOnlyList<AvailableUpdateInfo>> GetVendorManualLinksAsync(CancellationToken stop = default) => Some("link");
        public Task<IReadOnlyList<VendorBloatwareStatus>> ScanVendorBloatwareAsync(CancellationToken stop = default) => Task.FromResult<IReadOnlyList<VendorBloatwareStatus>>(new[] { new VendorBloatwareStatus() });
        public string Id => "fake.drivers"; public string Name => ""; public string Description => ""; public string Version => ""; public string StatusMessage => "";
        public bool RequiresElevation => false; public bool IsSupported => true; public bool IsEnabled { get; set; } = true;
        public Task InitializeAsync(CancellationToken stop = default) => Task.CompletedTask;
        public void Dispose() { }
    }

    private static MainViewModel Page(Drivers drivers) => Sandbox.Window(("_driverPlugin", drivers));

    public static TheoryData<Type> Failures => new() { typeof(HttpRequestException), typeof(TaskCanceledException), typeof(JsonException), typeof(InvalidOperationException), typeof(System.Xml.XmlException), typeof(KeyNotFoundException), typeof(IOException), typeof(COMException) };

    [Theory, MemberData(nameof(Failures))]
    public async Task Page_OneSourceThatFailsLeavesTheOther(Type failure)
    {
        var vm = Page(new Drivers { Graphics = _ => Drivers.Fails((Exception)Activator.CreateInstance(failure)!) });
        var error = await Record.ExceptionAsync(vm.CheckWindowsDriverUpdatesAsync);
        Assert.True(error == null, $"{failure.Name} from NVIDIA ends the search with an error window");
        Assert.Equal(new[] { "WU 1", "WU 2" }, vm.AvailableUpdates.Select(u => u.Info.Title));
        Assert.Contains("NVIDIA", vm.DriverScanStatus);
        Assert.False(vm.IsDriverBusy);
    }

    [Fact]
    public async Task Page_BothSourcesFail_SaysSoAndCanBeAskedAgain()
    {
        var drivers = new Drivers { Graphics = _ => Drivers.Fails(new HttpRequestException()), Windows = _ => Drivers.Fails(new InvalidOperationException()) };
        var vm = Page(drivers);
        await vm.CheckWindowsDriverUpdatesAsync();
        Assert.Empty(vm.AvailableUpdates);
        Assert.True(vm.DriverScanStatus.Contains("NVIDIA") && vm.DriverScanStatus.Contains("Windows Update"));
        (drivers.Graphics, drivers.Windows) = (_ => Drivers.Some("N"), _ => Drivers.Some("W"));
        await vm.CheckWindowsDriverUpdatesAsync();
        Assert.Equal(2, vm.AvailableUpdates.Count);
    }

    [Fact]
    public async Task Page_AskedAgainInTheMiddle_ShowsNothingTwice()
    {
        var gate = new TaskCompletionSource();
        var drivers = new Drivers { Windows = async _ => { await gate.Task; return await Drivers.Some("WU 1", "WU 2"); } };
        var vm = Page(drivers);
        var first = vm.CheckWindowsDriverUpdatesAsync();
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => vm.CheckWindowsDriverUpdatesAsync()));
        gate.SetResult();
        await first;
        await vm.CheckWindowsDriverUpdatesAsync();
        Assert.Equal(2, drivers.Searches);
        Assert.Equal(vm.AvailableUpdates.Count, vm.AvailableUpdates.Select(u => u.Info.Id).Distinct().Count());
        Assert.Equal(3, vm.AvailableUpdates.Count);
    }

    [Fact]
    public async Task Page_OpenedTwice_CountsEveryDriverOnce()
    {
        var vm = Page(new Drivers());
        var open = typeof(MainViewModel).GetMethod("OpenDriversAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        await Task.WhenAll((Task)open.Invoke(vm, null)!, (Task)open.Invoke(vm, null)!);
        await (Task)open.Invoke(vm, null)!;
        Assert.Equal((2, 1, 1), (vm.FilteredDrivers.Count, vm.DriversFine, vm.DriversBroken));
        Assert.Equal((3, 1, 1), (vm.AvailableUpdates.Count, vm.VendorLinks.Count, vm.BloatwareList.Count));
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Page_ASearchCanBeCancelled(bool ofWindows)
    {
        // Windows Update may take many minutes. Without a way to stop it the page stays busy, and the search outlives the program.
        CancellationToken given = default;
        Task<IReadOnlyList<AvailableUpdateInfo>> Take(CancellationToken stop) { given = stop; return Drivers.Some(); }
        var drivers = new Drivers();
        if (ofWindows) drivers.Windows = Take; else drivers.Graphics = Take;
        await Page(drivers).CheckWindowsDriverUpdatesAsync();
        Assert.True(given.CanBeCanceled, $"{(ofWindows ? "Windows Update" : "NVIDIA")} is asked without any way to cancel");
    }
}
