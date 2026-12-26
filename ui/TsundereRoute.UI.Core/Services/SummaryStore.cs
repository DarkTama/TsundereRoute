using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Json;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.PingTracer;

namespace TsundereRoute.UI.Core.Services;

public sealed partial class SummaryStore : ObservableObject, IDisposable
{

    private readonly IApiClient _apiClient;
    private readonly IRuntimeInfoProvider _runtimeInfoProvider;
    private readonly SseClient _sseClient;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILocalizer? _localizer;

    private int _languageSynced;
    private bool _disposed;

    public ActiveLinkTimeline LinkTimeline { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected))]
    [NotifyPropertyChangedFor(nameof(ShowConnectionBanner))]
    [NotifyPropertyChangedFor(nameof(IsBackendNotRunning))]
    [NotifyPropertyChangedFor(nameof(IsUnauthorized))]
    private ConnectionState _connectionState = ConnectionState.Connecting;

    [ObservableProperty]
    private SummarySnapshot? _summary;

    [ObservableProperty]
    private string? _lastErrorMessage;

    private volatile bool _tsundereQuotesEnabled = true;

    public SummaryStore(
        IApiClient apiClient,
        IRuntimeInfoProvider runtimeInfoProvider,
        SseClient sseClient,
        IUiDispatcher dispatcher,
        ILocalizer? localizer = null)
    {
        _apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
        _runtimeInfoProvider = runtimeInfoProvider ?? throw new ArgumentNullException(nameof(runtimeInfoProvider));
        _sseClient = sseClient ?? throw new ArgumentNullException(nameof(sseClient));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _localizer = localizer;

        _sseClient.Connected += OnSseConnected;
        _sseClient.Disconnected += OnSseDisconnected;
        _sseClient.EventReceived += OnSseEventReceived;
    }

    public bool IsConnected => ConnectionState == ConnectionState.Connected;

    public bool ShowConnectionBanner =>
        ConnectionState is ConnectionState.BackendNotRunning or ConnectionState.Unauthorized;

    public bool IsBackendNotRunning => ConnectionState == ConnectionState.BackendNotRunning;

    public bool IsUnauthorized => ConnectionState == ConnectionState.Unauthorized;

    public bool TsundereQuotesEnabled => _tsundereQuotesEnabled;

    partial void OnSummaryChanged(SummarySnapshot? value)
    {
        if (value is null)
        {
            return;
        }

        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        LinkTimeline.Record(nowMs, value.ActiveLink, nowMs - PingSeriesBuffer.MaxRetentionMs);
    }

    public void SetTsundereQuotesEnabled(bool enabled) => _tsundereQuotesEnabled = enabled;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _sseClient.Start();
    }

    public void RetryNow()
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.TryEnqueue(() =>
        {
            ConnectionState = ConnectionState.Connecting;
            LastErrorMessage = null;
        });

        _runtimeInfoProvider.Refresh();
        _sseClient.RetryNow();
    }

    public Task StopAsync() => _sseClient.StopAsync();

    private void OnSseConnected(object? sender, SseConnectedEventArgs e)
    {
        _dispatcher.TryEnqueue(() =>
        {
            ConnectionState = ConnectionState.Connected;
            LastErrorMessage = null;
        });

        if (e.IsReconnect)
        {
            _ = RefreshSnapshotAsync();
        }

        if (_localizer is not null && Interlocked.Exchange(ref _languageSynced, 1) == 0)
        {
            _ = RefreshConfigAsync();
        }
    }

    private void OnSseDisconnected(object? sender, SseDisconnectedEventArgs e)
    {
        if (e.Reason == SseDisconnectReason.Cancelled)
        {
            return;
        }

        ConnectionState nextState = e.Reason switch
        {
            SseDisconnectReason.BackendNotRunning => ConnectionState.BackendNotRunning,
            SseDisconnectReason.Unauthorized => ConnectionState.Unauthorized,
            _ => _runtimeInfoProvider.IsBackendRunning ? ConnectionState.Connecting : ConnectionState.BackendNotRunning
        };

        _dispatcher.TryEnqueue(() =>
        {
            ConnectionState = nextState;
            LastErrorMessage = e.Exception?.Message;
        });
    }

    /// <summary>Raised on the stream's thread for each backend notification.</summary>
    public event EventHandler<BackendNotification>? NotificationReceived;

    private void OnSseEventReceived(object? sender, SseEvent sseEvent)
    {
        if (string.Equals(sseEvent.EventName, "notification", StringComparison.OrdinalIgnoreCase))
        {
            RaiseNotification(sseEvent.Data);
            return;
        }

        if (!string.Equals(sseEvent.EventName, "summary", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(sseEvent.EventName, "message", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            SummarySnapshot? snapshot = JsonSerializer.Deserialize(sseEvent.Data, CoreJsonContext.Default.SummarySnapshot);
            if (snapshot is not null)
            {
                _dispatcher.TryEnqueue(() =>
                {
                    Summary = snapshot;
                    if (ConnectionState != ConnectionState.Connected)
                    {
                        ConnectionState = ConnectionState.Connected;
                    }
                });
            }
        }
        catch (JsonException)
        {
            // Ignore malformed SSE event payload; stream remains alive.
        }
    }

    private void RaiseNotification(string data)
    {
        try
        {
            BackendNotification? notification = JsonSerializer.Deserialize(data, CoreJsonContext.Default.BackendNotification);
            if (notification is { Title.Length: > 0 })
            {
                NotificationReceived?.Invoke(this, notification);
            }
        }
        catch (JsonException)
        {
            // Ignore malformed payload; stream remains alive.
        }
    }

    private async Task RefreshSnapshotAsync()
    {
        try
        {
            SummarySnapshot snapshot = await _apiClient.GetSummaryAsync().ConfigureAwait(false);
            _dispatcher.TryEnqueue(() => Summary = snapshot);
        }
        catch (ApiUnauthorizedException)
        {
            _dispatcher.TryEnqueue(() => ConnectionState = ConnectionState.Unauthorized);
        }
        catch (BackendNotRunningException)
        {
            _dispatcher.TryEnqueue(() => ConnectionState = ConnectionState.BackendNotRunning);
        }
        catch (Exception)
        {
            // Stream will surface connectivity failures if persistent.
        }
    }

    /// <summary>Re-reads language and the quotes setting from the backend config.</summary>
    public async Task RefreshConfigAsync()
    {
        try
        {
            AppConfig config = await _apiClient.GetConfigAsync().ConfigureAwait(false);
            _tsundereQuotesEnabled = config.TsundereQuotes;
            _localizer?.SetLanguage(config.Language);
        }
        catch (Exception)
        {
            // Allow retry on next connect if initial config fetch fails.
            Interlocked.Exchange(ref _languageSynced, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _sseClient.Connected -= OnSseConnected;
        _sseClient.Disconnected -= OnSseDisconnected;
        _sseClient.EventReceived -= OnSseEventReceived;
        _sseClient.Dispose();
    }
}
