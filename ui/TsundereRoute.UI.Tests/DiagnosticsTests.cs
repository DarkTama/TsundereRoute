using System.IO.Compression;
using System.Net;
using System.Text;
using TsundereRoute.UI.Core.Diagnostics;
using TsundereRoute.UI.Core.Services;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class DiagnosticsTests : IDisposable
{
    private static readonly string Token = new('a', 64);

    private readonly string _dir = Directory.CreateTempSubdirectory("tr-diag-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void SsidsKeepTheSamePlaceholder()
    {
        DiagnosticsMasker masker = new();
        masker.AddSsid("Home");
        masker.AddSsid("Home 5G");
        masker.AddSsid("Bob's Phone");

        Assert.Equal("ssid-2, ssid-1, Homepage", masker.Mask("Home 5G, home, Homepage"));
        Assert.Contains("ssid-3", masker.MaskJson("""{"a":"Bob\u0027s Phone"}"""), StringComparison.Ordinal);
        Assert.Contains("ssid-1", masker.MaskJson("""["Home"]"""), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("gw 192.168.1.1 ip=10.0.0.5:80, again 192.168.1.1.", "gw x.x.x.1 ip=x.x.x.2:80, again x.x.x.1.")]
    [InlineData("1.1.1.1 8.8.8.8 9.9.9.9 127.0.0.1:9099 ::1", "1.1.1.1 8.8.8.8 9.9.9.9 127.0.0.1:9099 ::1")]
    [InlineData("fe80::1c2b:3d4e%12 and [2001:db8::5]:443", "ipv6-1 and [ipv6-2]:443")]
    [InlineData("from 2001:db8::5: timeout", "from ipv6-1: timeout")]
    [InlineData("12:34:56 version 1.2.3", "12:34:56 version 1.2.3")]
    [InlineData("mac AA-BB-CC-DD-EE-FF / aa:bb:cc:dd:ee:ff", "mac xx:xx:xx:xx:xx:xx / xx:xx:xx:xx:xx:xx")]
    public void MasksAddresses(string input, string expected) =>
        Assert.Equal(expected, new DiagnosticsMasker().Mask(input));

    [Fact]
    public void MasksPathsNamesSidsAndTokens()
    {
        DiagnosticsMasker masker = new();
        masker.AddUserName("alice");
        masker.AddHostName("ALICE-PC");
        masker.AddToken("secret-token");

        Assert.Equal(
            @"C:\Users\<user>\AppData on <host> by <user> <sid>",
            masker.Mask(@"C:\Users\alice\AppData on ALICE-PC by alice S-1-5-21-1-2-3-1001"));
        Assert.Equal(@"D:/Users/<user>/x", masker.Mask(@"D:/Users/someone else/x"));
        Assert.Equal("<token> Bearer <token> <token>", masker.Mask($"secret-token Bearer abc.def {Token}"));
    }

    [Fact]
    public async Task ExportMasksEveryFile()
    {
        string user = Path.Combine(_dir, "user");
        string logs = Path.Combine(_dir, "logs");
        Directory.CreateDirectory(user);
        Directory.CreateDirectory(logs);
        File.WriteAllText(
            Path.Combine(user, "tsundereroute.json"),
            """{"wifi_priority_ssids":["CafeNet"],"probe_targets":["192.168.7.7"]}""");
        File.WriteAllText(Path.Combine(user, "ui-state.json"), """{"widget":{"note":"192.168.7.7"}}""");
        File.WriteAllText(
            Path.Combine(logs, "tsundereroute.log"),
            $"alice joined CafeNet and OfficeNet from 192.168.7.7 token {Token}\nload settings of carol: denied\n");
        string old = Path.Combine(logs, "pingtracer-2000-01-01.csv");
        File.WriteAllText(old, "old");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-30));

        File.WriteAllText(
            Path.Combine(_dir, "runtime.json"),
            """{"base_url":"http://127.0.0.1:9099","token":"live-token","pid":1,"version":"1.2.0"}""");
        using RuntimeInfoProvider live = new(
            runtimeFilePath: Path.Combine(_dir, "runtime.json"), isProcessAlive: _ => true, watchFile: false);
        ApiClient api = new(live, new HttpClient(new Backend()));
        string zipPath = Path.Combine(_dir, "diag.zip");

        await new DiagnosticsExporter(api, live, new DiagnosticsSources
        {
            AppVersion = "1.2.0",
            UserDataDirectory = user,
            ServiceLogDirectory = logs,
            UserName = "alice",
            MachineName = "ALICE-PC"
        }).ExportAsync(zipPath);

        using ZipArchive zip = ZipFile.OpenRead(zipPath);
        string[] names = zip.Entries.Select(e => e.FullName).ToArray();
        Assert.Contains("about.txt", names);
        Assert.Contains("api/health.json", names);
        Assert.Contains("api/summary.json", names);
        Assert.Contains("api/adapters.json", names);
        Assert.Contains("config/tsundereroute.json", names);
        Assert.Contains("config/ui-state.json", names);
        Assert.Contains("logs/service/tsundereroute.log", names);
        Assert.DoesNotContain("logs/service/pingtracer-2000-01-01.csv", names);

        string all = string.Concat(zip.Entries.Select(e =>
        {
            using StreamReader reader = new(e.Open());
            return reader.ReadToEnd();
        }));
        foreach (string secret in new[] { "CafeNet", "OfficeNet", "192.168.7.7", "alice", "carol", "bob", "live-token", Token })
        {
            Assert.DoesNotContain(secret, all, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class Backend : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string? body = request.RequestUri!.AbsolutePath switch
            {
                "/api/health" => """{"ok":true,"version":"1.2.0","is_admin":true,"active_user":"bob"}""",
                "/api/summary" => """{"mode":"auto","active_ssid":"OfficeNet"}""",
                "/api/adapters" => """[{"name":"Wi-Fi","ipv4":["192.168.7.7"],"gateway":"192.168.7.1"}]""",
                _ => null
            };
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) });
        }
    }
}
