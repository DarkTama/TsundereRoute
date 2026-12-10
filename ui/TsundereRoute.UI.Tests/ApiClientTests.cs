using System.Net;
using System.Text;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class ApiClientTests
{
    [Fact]
    public async Task UnauthorizedResponse_ReloadsRuntimeInfoOnceAndRetries()
    {
        FakeRuntimeInfoProvider runtime = new(
            initial: new RuntimeInfo { BaseUrl = "http://127.0.0.1:9099", Token = "stale-token", Pid = 10, Version = "1.0" },
            onRefresh: () => new RuntimeInfo { BaseUrl = "http://127.0.0.1:9099", Token = "fresh-token", Pid = 11, Version = "1.0" });

        List<string?> seenTokens = [];
        bool originHeaderSeen = false;

        using FakeHttpMessageHandler handler = new(req =>
        {
            if (req.Headers.Contains("Origin"))
            {
                originHeaderSeen = true;
            }

            string? auth = req.Headers.Authorization?.Parameter;
            seenTokens.Add(auth);

            if (auth == "stale-token")
            {
                return JsonResponse(HttpStatusCode.Unauthorized, """{"error":"unauthorized"}""");
            }

            return JsonResponse(HttpStatusCode.OK, """{"ok":true,"version":"1.0","is_admin":true}""");
        });

        using HttpClient httpClient = new(handler);
        ApiClient client = new(runtime, httpClient);

        HealthResponse health = await client.GetHealthAsync();

        Assert.True(health.Ok);
        Assert.True(health.IsAdmin);
        Assert.Equal("1.0", health.Version);
        Assert.Equal(1, runtime.RefreshCount);
        Assert.Equal(["stale-token", "fresh-token"], seenTokens);
        Assert.False(originHeaderSeen);
    }

    [Fact]
    public async Task PersistentUnauthorized_ThrowsApiUnauthorizedExceptionAfterSingleRetry()
    {
        FakeRuntimeInfoProvider runtime = new(
            initial: new RuntimeInfo { BaseUrl = "http://127.0.0.1:9099", Token = "bad-1", Pid = 10, Version = "1.0" },
            onRefresh: () => new RuntimeInfo { BaseUrl = "http://127.0.0.1:9099", Token = "bad-2", Pid = 10, Version = "1.0" });

        int requestCount = 0;
        using FakeHttpMessageHandler handler = new(_ =>
        {
            requestCount++;
            return JsonResponse(HttpStatusCode.Unauthorized, """{"error":"invalid token"}""");
        });

        using HttpClient httpClient = new(handler);
        ApiClient client = new(runtime, httpClient);

        ApiUnauthorizedException ex = await Assert.ThrowsAsync<ApiUnauthorizedException>(() => client.GetSummaryAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.Equal("invalid token", ex.ErrorMessage);
        Assert.Equal(1, runtime.RefreshCount);
        Assert.Equal(2, requestCount);
    }

    [Fact]
    public async Task ErrorPayload_MapsToTypedApiException()
    {
        FakeRuntimeInfoProvider runtime = new(
            initial: new RuntimeInfo { BaseUrl = "http://127.0.0.1:9099", Token = "tok", Pid = 10, Version = "1.0" },
            onRefresh: () => null);

        using FakeHttpMessageHandler handler = new(_ =>
            JsonResponse(HttpStatusCode.BadRequest, """{"error":"unknown mode"}"""));

        using HttpClient httpClient = new(handler);
        ApiClient client = new(runtime, httpClient);

        ApiException ex = await Assert.ThrowsAsync<ApiException>(() => client.SetModeAsync("invalid"));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal("unknown mode", ex.ErrorMessage);
    }

    [Fact]
    public async Task MissingRuntimeInfo_ThrowsBackendNotRunningException()
    {
        FakeRuntimeInfoProvider runtime = new(initial: null, onRefresh: () => null);
        using FakeHttpMessageHandler handler = new(_ => throw new InvalidOperationException("Should not call HTTP"));
        using HttpClient httpClient = new(handler);
        ApiClient client = new(runtime, httpClient);

        await Assert.ThrowsAsync<BackendNotRunningException>(() => client.GetSummaryAsync());
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode code, string json) =>
        new(code)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class FakeRuntimeInfoProvider : IRuntimeInfoProvider
    {
        private readonly Func<RuntimeInfo?> _onRefresh;

        public FakeRuntimeInfoProvider(RuntimeInfo? initial, Func<RuntimeInfo?> onRefresh)
        {
            Current = initial;
            _onRefresh = onRefresh;
        }

        public int RefreshCount { get; private set; }
        public RuntimeInfo? Current { get; private set; }
        public string? BaseUrl => Current?.BaseUrl;
        public string? Token => Current?.Token;
        public bool IsBackendRunning => Current is not null;
        public event EventHandler<RuntimeInfo?>? Changed;

        public RuntimeInfo? Refresh()
        {
            RefreshCount++;
            Current = _onRefresh();
            Changed?.Invoke(this, Current);
            return Current;
        }

        public void Dispose() { }
    }

    private sealed class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_responder(request));
    }
}
