using System.Globalization;
using System.Net;
using System.Text;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Traceroute;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class TracerouteTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _statePath;

    public TracerouteTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"tr-trace-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _statePath = Path.Combine(_tempDir, "ui-state.json");
    }

    [Theory]
    [InlineData("en", TraceVerdictKind.Collecting, 0, 7, false, TracerouteVerdictSeverity.Info, "Collecting samples (7/20 rounds)...")]
    [InlineData("en", TraceVerdictKind.Healthy, 0, 20, false, TracerouteVerdictSeverity.Success, "Healthy: packets reach the destination without persistent loss.")]
    [InlineData("en", TraceVerdictKind.LocalNetwork, 1, 20, false, TracerouteVerdictSeverity.Error, "Packet loss starts at hop 1")]
    [InlineData("en", TraceVerdictKind.IspOrBeyond, 4, 25, false, TracerouteVerdictSeverity.Warning, "hop 4")]
    [InlineData("en", TraceVerdictKind.DestinationUnanswered, 0, 20, false, TracerouteVerdictSeverity.Warning, "Destination did not answer ICMP probes")]
    [InlineData("en", TraceVerdictKind.IspOrBeyond, 4, 25, true, TracerouteVerdictSeverity.Warning, "hop 4! Go show this report to your ISP")]
    [InlineData("id", TraceVerdictKind.LocalNetwork, 1, 20, false, TracerouteVerdictSeverity.Error, "hop 1 (jaringan lokal / Wi-Fi)")]
    [InlineData("id", TraceVerdictKind.Healthy, 0, 22, true, TracerouteVerdictSeverity.Success, "bukan berarti aku yang beresin")]
    public void VerdictFormatter_SelectsLocalizedNeutralAndTsundereText(
        string lang,
        string kind,
        int hop,
        int rounds,
        bool tsundereQuotes,
        TracerouteVerdictSeverity expectedSeverity,
        string expectedSubstring)
    {
        Localizer loc = new();
        loc.SetLanguage(lang);

        TracerouteVerdictBanner banner = TracerouteVerdictFormatter.Format(
            new TraceVerdict { Kind = kind, Hop = hop },
            rounds,
            tsundereQuotes,
            loc);

        Assert.Equal(expectedSeverity, banner.Severity);
        Assert.Contains(expectedSubstring, banner.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportFormatter_BuildsPlainTextReportWithAdaptersHopsAndVerdict()
    {
        Localizer loc = new();
        loc.SetLanguage("en");

        TraceStatus status = new()
        {
            Running = false,
            Target = "sg.valve.net",
            TargetIp = "103.10.124.1",
            MaxHops = 30,
            Sessions =
            [
                new TraceSessionStatus
                {
                    Adapter = "Ethernet",
                    SourceIp = "192.168.1.10",
                    Rounds = 25,
                    Reached = true,
                    Verdict = new TraceVerdict { Kind = TraceVerdictKind.IspOrBeyond, Hop = 3 },
                    Hops =
                    [
                        new TraceHopStats { Hop = 1, Address = "192.168.1.1", Sent = 25, Received = 25, LossPct = 0, LastMs = 1.2, AvgMs = 1.1, BestMs = 0.8, WorstMs = 2.0, JitterMs = 0.3 },
                        new TraceHopStats { Hop = 2, Address = "*", Sent = 25, Received = 0, LossPct = 100, LastMs = -1, AvgMs = -1, BestMs = -1, WorstMs = -1, JitterMs = -1 },
                        new TraceHopStats { Hop = 3, Address = "103.10.124.1", Hostname = "sg.valve.net", Sent = 25, Received = 20, LossPct = 20, LastMs = 28.4, AvgMs = 27.9, BestMs = 25.0, WorstMs = 35.1, JitterMs = 2.2 }
                    ]
                }
            ]
        };

        string report = TracerouteReportFormatter.BuildTextReport(
            status,
            new DateTimeOffset(2026, 12, 11, 11, 30, 0, TimeSpan.FromHours(7)),
            tsundereQuotes: false,
            loc,
            CultureInfo.GetCultureInfo("en-US"));

        Assert.Contains("Traceroute / MTR Report", report, StringComparison.Ordinal);
        Assert.Contains("Timestamp: 2026-12-11 11:30:00 +07:00", report, StringComparison.Ordinal);
        Assert.Contains("Target: sg.valve.net [103.10.124.1]", report, StringComparison.Ordinal);
        Assert.Contains("Adapter: Ethernet (192.168.1.10) - 25 rounds", report, StringComparison.Ordinal);
        Assert.Contains("Verdict: Packet loss begins at hop 3", report, StringComparison.Ordinal);
        Assert.Contains("192.168.1.1", report, StringComparison.Ordinal);
        Assert.Contains("*", report, StringComparison.Ordinal);
        Assert.Contains("sg.valve.net (103.10.124.1)", report, StringComparison.Ordinal);
        Assert.Contains("20.0%", report, StringComparison.Ordinal);
        Assert.Contains("--", report, StringComparison.Ordinal);
    }

    [Fact]
    public void WindowStateStore_RemembersLastFiveTargetsAndPreservesOtherSections()
    {
        WindowStateStore store = new(_statePath);
        store.Save(new WindowBoundsState { X = 10, Y = 20, Width = 900, Height = 600 });

        string[] inputs = ["1.1.1.1", "8.8.8.8", "9.9.9.9", "sg.valve.net", "riot.de", "8.8.8.8", "cloudflare.com"];
        foreach (string t in inputs)
        {
            store.RecordTracerouteTarget(t, 25);
        }

        TracerouteState loaded = store.LoadTracerouteState();
        Assert.Equal(25, loaded.MaxHops);
        Assert.Equal(
            ["cloudflare.com", "8.8.8.8", "riot.de", "sg.valve.net", "9.9.9.9"],
            loaded.RecentTargets.ToArray());

        // Saving bounds again preserves traceroute recent targets.
        store.Save(new WindowBoundsState { X = 50, Y = 60, Width = 1000, Height = 700 });
        Assert.Equal(5, store.LoadTracerouteState().RecentTargets.Count);
    }

    [Fact]
    public void CommandLineOptions_NormalizesTraceroutePage()
    {
        Assert.Equal("traceroute", CommandLineOptions.NormalizePage("traceroute"));
        Assert.Equal("traceroute", CommandLineOptions.NormalizePage("trace"));
        Assert.Equal("traceroute", CommandLineOptions.NormalizePage("MTR"));
    }

    [Fact]
    public void AdapterSelector_PrefersConnectedNonVirtualAdapters()
    {
        AdapterInfo[] adapters =
        [
            new() { Name = "Ethernet", Status = "up", Virtual = false, Ipv4 = ["192.168.1.10"] },
            new() { Name = "Wi-Fi", Status = "down", Virtual = false, Ipv4 = [] },
            new() { Name = "vEthernet", Status = "up", Virtual = true, Ipv4 = ["172.18.0.1"] }
        ];

        IReadOnlyList<AdapterInfo> selected = TracerouteAdapterSelector.SelectConnectedAdapters(adapters);
        AdapterInfo single = Assert.Single(selected);
        Assert.Equal("Ethernet", single.Name);
    }

    [Fact]
    public async Task ApiClient_TraceEndpointsRoundTrip()
    {
        FakeRuntimeInfoProvider runtime = new(
            initial: new RuntimeInfo { BaseUrl = "http://127.0.0.1:9099", Token = "tok", Pid = 10, Version = "1.0" },
            onRefresh: () => null);

        List<string> paths = [];
        using FakeHttpMessageHandler handler = new(req =>
        {
            paths.Add($"{req.Method.Method} {req.RequestUri!.AbsolutePath}");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"running":true,"target":"1.1.1.1","target_ip":"1.1.1.1","max_hops":30,"sessions":[]}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        using HttpClient httpClient = new(handler);
        ApiClient client = new(runtime, httpClient);

        TraceStatus s1 = await client.StartTraceAsync(new TraceStartRequest { Target = "1.1.1.1", MaxHops = 30 });
        TraceStatus s2 = await client.GetTraceStatusAsync();
        TraceStatus s3 = await client.StopTraceAsync();

        Assert.True(s1.Running);
        Assert.Equal("1.1.1.1", s2.Target);
        Assert.Equal(30, s3.MaxHops);
        Assert.Equal(
            ["POST /api/trace/start", "GET /api/trace/status", "POST /api/trace/stop"],
            paths);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class FakeRuntimeInfoProvider : IRuntimeInfoProvider
    {
        private readonly Func<RuntimeInfo?> _onRefresh;

        public FakeRuntimeInfoProvider(RuntimeInfo? initial, Func<RuntimeInfo?> onRefresh)
        {
            Current = initial;
            _onRefresh = onRefresh;
        }

        public RuntimeInfo? Current { get; private set; }
        public string? BaseUrl => Current?.BaseUrl;
        public string? Token => Current?.Token;
        public bool IsBackendRunning => Current is not null;
        public event EventHandler<RuntimeInfo?>? Changed { add { } remove { } }

        public RuntimeInfo? Refresh()
        {
            Current = _onRefresh();
            return Current;
        }

        public void Dispose() { }
    }

    private sealed class FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
