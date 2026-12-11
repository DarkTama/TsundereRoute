using System.Globalization;
using System.Net;
using System.Text;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class SummaryStoreTests
{
    [Fact]
    public async Task SummaryStore_ReceivesInitialEventAndRefetchesSnapshotAfterReconnect()
    {
        StaticRuntimeInfoProvider runtime = new(new RuntimeInfo
        {
            BaseUrl = "http://127.0.0.1:9099",
            Token = "tok",
            Pid = 123,
            Version = "1.0.0"
        });

        int sseAttempts = 0;
        int summaryApiCalls = 0;
        List<TimeSpan> recordedDelays = [];
        TaskCompletionSource secondSnapshotApplied = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using FakeHandler sseHandler = new(req =>
        {
            sseAttempts++;
            if (sseAttempts == 1)
            {
                string sse = "event: summary\n" +
                             "data: {\"mode\":\"auto\",\"active_link\":\"primary\",\"failover_policy\":\"auto\",\"primary_name\":\"Ethernet\",\"secondary_name\":\"Wi-Fi\",\"primary_state\":\"HEALTHY\",\"secondary_state\":\"HEALTHY\",\"latency_ms\":10.5,\"pending\":false,\"active_ssid\":\"\"}\n\n";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sse, Encoding.UTF8, "text/event-stream")
                };
            }

            // Second connection stays open briefly until cancelled
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new BlockingStreamContent()
            };
        });

        using FakeHandler apiHandler = new(req =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path == "/api/summary")
            {
                summaryApiCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"mode":"force_secondary","active_link":"secondary","failover_policy":"auto","primary_name":"Ethernet","secondary_name":"Wi-Fi","primary_state":"DOWN","secondary_state":"HEALTHY","latency_ms":24.0,"pending":false,"active_ssid":"CafeWifi"}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            if (path == "/api/config")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"language":"id","tsundere_quotes":false}""", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using HttpClient sseHttpClient = new(sseHandler);
        using HttpClient apiHttpClient = new(apiHandler);

        Localizer localizer = new(osCultureProvider: () => new CultureInfo("en-US"));
        ApiClient apiClient = new(runtime, apiHttpClient);
        SseClient sseClient = new(
            runtime,
            sseHttpClient,
            "/api/summary/stream",
            delayAsync: (delay, _) =>
            {
                recordedDelays.Add(delay);
                return Task.CompletedTask;
            });

        using SummaryStore store = new(apiClient, runtime, sseClient, ImmediateUiDispatcher.Instance, localizer);
        store.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SummaryStore.Summary) && store.Summary?.ActiveSsid == "CafeWifi")
            {
                secondSnapshotApplied.TrySetResult();
            }
        };

        store.Start();

        Task completed = await Task.WhenAny(secondSnapshotApplied.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        await store.StopAsync();

        Assert.Same(secondSnapshotApplied.Task, completed);
        Assert.Equal(1, summaryApiCalls);
        Assert.Contains(TimeSpan.FromSeconds(1), recordedDelays);
        Assert.Equal("CafeWifi", store.Summary?.ActiveSsid);
        Assert.Equal(LinkMode.ForceSecondary, store.Summary?.Mode);
        Assert.Equal("id", localizer.CurrentLanguage);
        Assert.False(store.TsundereQuotesEnabled);

        store.SetTsundereQuotesEnabled(true);
        Assert.True(store.TsundereQuotesEnabled);
    }

    private sealed class StaticRuntimeInfoProvider : IRuntimeInfoProvider
    {
        public StaticRuntimeInfoProvider(RuntimeInfo? info) => Current = info;
        public RuntimeInfo? Current { get; }
        public string? BaseUrl => Current?.BaseUrl;
        public string? Token => Current?.Token;
        public bool IsBackendRunning => Current is not null;
        public event EventHandler<RuntimeInfo?>? Changed { add { } remove { } }
        public RuntimeInfo? Refresh() => Current;
        public void Dispose() { }
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_responder(request));
    }

    private sealed class BlockingStreamContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.CompletedTask;
        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
            Task.FromResult<Stream>(new WaitForeverStream());
    }

    private sealed class WaitForeverStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
