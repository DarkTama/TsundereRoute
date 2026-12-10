using System.Net;
using System.Security.Cryptography;
using System.Text;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Updates;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class UpdateTests : IDisposable
{
    private const string Download = "https://github.com/DarkTama/TsundereRoute/releases/download/v1.2.0/";
    private const string SetupName = "TsundereRoute-Setup-1.2.0.exe";
    private static readonly byte[] Setup = Encoding.ASCII.GetBytes("not really an installer");
    private static readonly string SetupHash = Convert.ToHexString(SHA256.HashData(Setup)).ToLowerInvariant();

    private readonly string _dir = Directory.CreateTempSubdirectory("tr-update-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("1.1.9", "1.2.0", true)]
    [InlineData("1.2.0", "1.2.0", false)]
    [InlineData("1.3.0", "1.2.0", false)]
    [InlineData("1.2.0-rc.1", "1.2.0", true)]
    [InlineData("1.9.0", "1.10.0", true)]
    public void ComparesVersions(string current, string latest, bool older) =>
        Assert.Equal(older, AppVersion.TryParse(current)!.IsOlderThan(AppVersion.TryParse(latest)!));

    [Theory]
    [InlineData("dev")]
    [InlineData("7921bc7")]
    [InlineData("1234567")]
    [InlineData("1.2.0-3-gabc1234")]
    [InlineData("1.2.0-dirty")]
    [InlineData("1.2")]
    [InlineData("")]
    public void DevelopmentBuildsAreNotVersions(string text) => Assert.Null(AppVersion.TryParse(text));

    [Fact]
    public void ParsesReleaseJson()
    {
        ReleaseInfo release = UpdateService.ParseRelease(ReleaseJson())!;

        Assert.Equal("1.2.0", release.Version);
        Assert.Equal(Download + SetupName, release.SetupUrl);
        Assert.Equal(Download + SetupName + ".sha256", release.ChecksumUrl);
        Assert.Equal("https://github.com/DarkTama/TsundereRoute/releases/tag/v1.2.0", release.NotesUrl);
    }

    [Fact]
    public void IgnoresUnusableReleases()
    {
        Assert.Null(UpdateService.ParseRelease(ReleaseJson(prerelease: true)));
        Assert.Null(UpdateService.ParseRelease(ReleaseJson(tag: "v1.2.0-rc.1")));
        Assert.Null(UpdateService.ParseRelease(ReleaseJson(downloadBase: "https://example.com/")));
        Assert.Null(UpdateService.ParseRelease("""{"tag_name":"v1.2.0","assets":[]}"""));
        Assert.Equal(
            UpdateFailure.BadResponse,
            Assert.Throws<UpdateException>(() => UpdateService.ParseRelease("<html>")).Failure);
    }

    [Theory]
    [InlineData(Download + SetupName, true)]
    [InlineData("http://github.com/DarkTama/TsundereRoute/releases/download/v1/a.exe", false)]
    [InlineData("https://github.com.evil.test/DarkTama/TsundereRoute/releases/download/v1/a.exe", false)]
    [InlineData("https://evil@github.com/DarkTama/TsundereRoute/releases/download/v1/a.exe", false)]
    [InlineData("https://github.com:444/DarkTama/TsundereRoute/releases/download/v1/a.exe", false)]
    [InlineData("https://github.com/Other/TsundereRoute/releases/download/v1/a.exe", false)]
    [InlineData("https://github.com/DarkTama/TsundereRoute/releases/download/../../../../x/a.exe", false)]
    [InlineData("https://github.com/DarkTama/TsundereRoute/releases/download/%2e%2e/%2e%2e/a.exe", false)]
    [InlineData(null, false)]
    public void AllowsOnlyThisRepositorysAssets(string? url, bool allowed) =>
        Assert.Equal(allowed, UpdateService.IsAllowedDownloadUrl(url));

    [Fact]
    public async Task DownloadsAndVerifies()
    {
        UpdateService service = Service($"{SetupHash}  {SetupName}\n");

        using VerifiedInstaller installer = await service.DownloadAsync(Release());

        Assert.Equal(Path.Combine(_dir, SetupName), installer.Path);
        Assert.Throws<IOException>(() => File.WriteAllText(installer.Path, "swapped"));
    }

    [Theory]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000  " + SetupName)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("{hash}  Other-Setup.exe")]
    public async Task RefusesBadMissingOrMisnamedChecksum(string checksum)
    {
        UpdateService service = Service(checksum.Replace("{hash}", SetupHash, StringComparison.Ordinal));

        UpdateException ex = await Assert.ThrowsAsync<UpdateException>(() => service.DownloadAsync(Release()));

        Assert.Equal(UpdateFailure.ChecksumMismatch, ex.Failure);
        Assert.False(File.Exists(Path.Combine(_dir, SetupName)));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, UpdateFailure.RateLimited)]
    [InlineData(HttpStatusCode.TooManyRequests, UpdateFailure.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, UpdateFailure.Network)]
    public async Task ReportsHttpFailures(HttpStatusCode status, UpdateFailure expected)
    {
        UpdateService service = new(new HttpClient(new Handler(_ => new HttpResponseMessage(status))), _dir);

        UpdateException ex = await Assert.ThrowsAsync<UpdateException>(() => service.GetLatestReleaseAsync());

        Assert.Equal(expected, ex.Failure);
    }

    [Fact]
    public async Task NoPublishedReleaseAndOfflineAreHandled()
    {
        UpdateService none = new(new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))), _dir);
        Assert.Null(await none.GetLatestReleaseAsync());

        UpdateService offline = new(new HttpClient(new Handler(_ => throw new HttpRequestException("offline"))), _dir);
        Assert.Equal(
            UpdateFailure.Network,
            (await Assert.ThrowsAsync<UpdateException>(() => offline.GetLatestReleaseAsync())).Failure);
    }

    [Fact]
    public void ThrottlesToOncePerDay()
    {
        DateTimeOffset now = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);

        Assert.True(UpdateController.IsCheckDue(null, now));
        Assert.False(UpdateController.IsCheckDue(now.AddHours(-23), now));
        Assert.True(UpdateController.IsCheckDue(now.AddHours(-24), now));
        Assert.True(UpdateController.IsCheckDue(now.AddDays(2), now));
    }

    [Fact]
    public async Task AutomaticChecksRespectThrottleToggleAndDevelopmentBuilds()
    {
        FakeService service = new() { Latest = Release() };
        DateTimeOffset now = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);
        WindowStateStore store = new(Path.Combine(_dir, "ui-state.json"));
        UpdateController controller = Controller(service, store, "1.1.0", () => now);
        int found = 0;
        controller.UpdateFound += (_, _) => found++;

        await controller.CheckIfDueAsync();
        await controller.CheckIfDueAsync();
        Assert.Equal((1, 1), (service.Checks, found));
        Assert.Equal(UpdatePhase.Available, controller.Phase);

        // A restart still offers the release without another request.
        Assert.Equal("1.2.0", Controller(service, store, "1.1.0", () => now).Available?.Version);
        // Once installed it is no longer offered.
        Assert.Null(Controller(service, store, "1.2.0", () => now).Available);

        now = now.AddHours(25);
        controller.AutoCheck = false;
        await controller.CheckIfDueAsync();
        Assert.Equal(1, service.Checks);

        // Saving window bounds keeps the preference.
        store.Save(new WindowBoundsState { Width = 900, Height = 600 });
        Assert.False(store.LoadUpdateState().AutoCheck);

        controller.AutoCheck = true;
        UpdateController dev = Controller(service, store, "dev", () => now);
        await dev.CheckIfDueAsync();
        await dev.CheckAsync();
        Assert.Equal(1, service.Checks);
        Assert.Equal(UpdatePhase.DevelopmentBuild, dev.Phase);
    }

    [Fact]
    public async Task DeclinedElevationKeepsTheAppRunning()
    {
        WindowStateStore store = new(Path.Combine(_dir, "ui-state.json"));
        store.UpdateUpdateState(s => s with { Available = Release() });
        UpdateController controller = new(Service($"{SetupHash}  {SetupName}"), store, "1.1.0", _ => false);
        bool started = false;
        controller.InstallerStarted += (_, _) => started = true;

        await controller.DownloadAndInstallAsync();

        Assert.False(started);
        Assert.Equal(UpdateFailure.LaunchFailed, controller.Failure);
    }

    private static UpdateController Controller(
        IUpdateService service, WindowStateStore store, string version, Func<DateTimeOffset> now) =>
        new(service, store, version, _ => true, now: now);

    private static ReleaseInfo Release() => new()
    {
        Version = "1.2.0",
        SetupUrl = Download + SetupName,
        ChecksumUrl = Download + SetupName + ".sha256"
    };

    private UpdateService Service(string checksum) => new(
        new HttpClient(new Handler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = request.RequestUri!.AbsoluteUri.EndsWith(".sha256", StringComparison.Ordinal)
                ? new StringContent(checksum)
                : new ByteArrayContent(Setup)
        })),
        _dir);

    private static string ReleaseJson(string tag = "v1.2.0", bool prerelease = false, string downloadBase = Download) =>
        $$"""
        {"tag_name":"{{tag}}","prerelease":{{(prerelease ? "true" : "false")}},"draft":false,
         "html_url":"https://github.com/DarkTama/TsundereRoute/releases/tag/{{tag}}",
         "assets":[
           {"name":"{{SetupName}}","browser_download_url":"{{downloadBase}}{{SetupName}}"},
           {"name":"{{SetupName}}.sha256","browser_download_url":"{{downloadBase}}{{SetupName}}.sha256"}]}
        """;

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(UpdateService.UserAgent, request.Headers.UserAgent.ToString());
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class FakeService : IUpdateService
    {
        public ReleaseInfo? Latest { get; init; }
        public int Checks { get; private set; }

        public Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken ct = default)
        {
            Checks++;
            return Task.FromResult(Latest);
        }

        public Task<VerifiedInstaller> DownloadAsync(
            ReleaseInfo release, IProgress<double>? progress = null, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
