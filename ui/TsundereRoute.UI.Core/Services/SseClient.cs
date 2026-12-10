using System.Net;
using System.Net.Http.Headers;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Services;

public enum SseDisconnectReason
{
    BackendNotRunning,
    Unauthorized,
    TransportError,
    Cancelled
}

public sealed class SseConnectedEventArgs : EventArgs
{
    public bool IsReconnect { get; }

    public SseConnectedEventArgs(bool isReconnect)
    {
        IsReconnect = isReconnect;
    }
}

public sealed class SseDisconnectedEventArgs : EventArgs
{
    public SseDisconnectReason Reason { get; }
    public Exception? Exception { get; }

    public SseDisconnectedEventArgs(SseDisconnectReason reason, Exception? exception = null)
    {
        Reason = reason;
        Exception = exception;
    }
}

public sealed class SseClient : IDisposable
{
    private static readonly TimeSpan BackendPollDelay = TimeSpan.FromSeconds(2);

    private readonly IRuntimeInfoProvider _runtimeInfoProvider;
    private readonly HttpClient _httpClient;
    private readonly string _relativePath;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly object _sync = new();

    private CancellationTokenSource? _runCts;
    private CancellationTokenSource? _waitWakeCts;
    private Task? _loopTask;
    private bool _hasConnectedBefore;
    private bool _disposed;

    public SseClient(
        IRuntimeInfoProvider runtimeInfoProvider,
        HttpClient httpClient,
        string relativePath,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        _runtimeInfoProvider = runtimeInfoProvider ?? throw new ArgumentNullException(nameof(runtimeInfoProvider));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _relativePath = relativePath ?? throw new ArgumentNullException(nameof(relativePath));
        _delayAsync = delayAsync ?? ((delay, ct) => Task.Delay(delay, ct));

        _runtimeInfoProvider.Changed += OnRuntimeInfoChanged;
    }

    public event EventHandler<SseConnectedEventArgs>? Connected;
    public event EventHandler<SseDisconnectedEventArgs>? Disconnected;
    public event EventHandler<SseEvent>? EventReceived;

    public void Start()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_loopTask is not null && !_loopTask.IsCompleted)
            {
                return;
            }

            _runCts = new CancellationTokenSource();
            _loopTask = Task.Run(() => RunLoopAsync(_runCts.Token));
        }
    }

    public void RetryNow()
    {
        CancellationTokenSource? wake;
        lock (_sync)
        {
            wake = _waitWakeCts;
        }

        try
        {
            wake?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public async Task StopAsync()
    {
        Task? loopTask;
        lock (_sync)
        {
            _runCts?.Cancel();
            loopTask = _loopTask;
        }

        if (loopTask is not null)
        {
            try
            {
                await loopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private void OnRuntimeInfoChanged(object? sender, RuntimeInfo? info)
    {
        RetryNow();
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        int attempt = 0;

        while (!ct.IsCancellationRequested)
        {
            RuntimeInfo? runtime = _runtimeInfoProvider.Refresh();
            if (runtime is null)
            {
                attempt = 0;
                Disconnected?.Invoke(this, new SseDisconnectedEventArgs(SseDisconnectReason.BackendNotRunning));
                await WaitWithWakeAsync(BackendPollDelay, ct).ConfigureAwait(false);
                continue;
            }

            try
            {
                using HttpResponseMessage response = await ConnectWithAuthRetryAsync(runtime, ct).ConfigureAwait(false);

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    Disconnected?.Invoke(this, new SseDisconnectedEventArgs(SseDisconnectReason.Unauthorized));
                    TimeSpan authDelay = ReconnectBackoff.GetDelay(attempt++);
                    await WaitWithWakeAsync(authDelay, ct).ConfigureAwait(false);
                    continue;
                }

                response.EnsureSuccessStatusCode();

                bool isReconnect = _hasConnectedBefore;
                _hasConnectedBefore = true;
                attempt = 0;
                Connected?.Invoke(this, new SseConnectedEventArgs(isReconnect));

                await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await foreach (SseEvent sseEvent in SseParser.ParseAsync(stream, ct).ConfigureAwait(false))
                {
                    EventReceived?.Invoke(this, sseEvent);
                }

                if (!ct.IsCancellationRequested)
                {
                    Disconnected?.Invoke(this, new SseDisconnectedEventArgs(SseDisconnectReason.TransportError));
                    TimeSpan eofDelay = ReconnectBackoff.GetDelay(attempt++);
                    await WaitWithWakeAsync(eofDelay, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Disconnected?.Invoke(this, new SseDisconnectedEventArgs(SseDisconnectReason.Cancelled));
                break;
            }
            catch (Exception ex)
            {
                SseDisconnectReason reason = _runtimeInfoProvider.Refresh() is null
                    ? SseDisconnectReason.BackendNotRunning
                    : SseDisconnectReason.TransportError;

                Disconnected?.Invoke(this, new SseDisconnectedEventArgs(reason, ex));

                TimeSpan delay = reason == SseDisconnectReason.BackendNotRunning
                    ? BackendPollDelay
                    : ReconnectBackoff.GetDelay(attempt++);

                await WaitWithWakeAsync(delay, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task<HttpResponseMessage> ConnectWithAuthRetryAsync(RuntimeInfo runtime, CancellationToken ct)
    {
        HttpResponseMessage response = await OpenStreamOnceAsync(runtime, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            RuntimeInfo? refreshed = _runtimeInfoProvider.Refresh();
            if (refreshed is null)
            {
                throw new BackendNotRunningException();
            }

            response = await OpenStreamOnceAsync(refreshed, ct).ConfigureAwait(false);
        }

        return response;
    }

    private Task<HttpResponseMessage> OpenStreamOnceAsync(RuntimeInfo runtime, CancellationToken ct)
    {
        string url = $"{runtime.BaseUrl.TrimEnd('/')}{_relativePath}";
        HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", runtime.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };

        return _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private async Task WaitWithWakeAsync(TimeSpan delay, CancellationToken ct)
    {
        using CancellationTokenSource wakeCts = new();
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, wakeCts.Token);

        lock (_sync)
        {
            _waitWakeCts = wakeCts;
        }

        try
        {
            await _delayAsync(delay, linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Woken early by RetryNow or runtime.json change.
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_waitWakeCts, wakeCts))
                {
                    _waitWakeCts = null;
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _runtimeInfoProvider.Changed -= OnRuntimeInfoChanged;
            _runCts?.Cancel();
            _runCts?.Dispose();
            _runCts = null;
        }
    }
}
