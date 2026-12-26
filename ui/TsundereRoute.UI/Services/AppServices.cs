using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.PingTracer;
using TsundereRoute.UI.Core.Rendering;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Updates;
using TsundereRoute.UI.Core.Widget;

namespace TsundereRoute.UI.Services;

/// <summary>
/// Application-wide service composition root accessible to pages and future widget windows.
/// </summary>
public sealed class AppServices : IDisposable
{
    private readonly HttpClient _apiHttpClient;
    private readonly HttpClient _sseHttpClient;
    private readonly HttpClient _updateHttpClient;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;

    public AppServices(DispatcherQueue uiDispatcherQueue)
    {
        UiDispatcher = new DispatcherQueueUiDispatcher(uiDispatcherQueue);
        Localizer = new Localizer(UiDispatcher);
        RuntimeInfoProvider = new RuntimeInfoProvider();
        WindowStateStore = new WindowStateStore();

        _apiHttpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        _sseHttpClient = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        ApiClient = new ApiClient(RuntimeInfoProvider, _apiHttpClient);
        SummaryStore = new SummaryStore(
            ApiClient,
            RuntimeInfoProvider,
            CreateSseClient("/api/summary/stream"),
            UiDispatcher,
            Localizer);

        WidgetHost = new WidgetHost();
        WindowManager = new WindowManager(
            () => new MainWindow(this),
            WidgetHost,
            () =>
            {
                Dispose();
                Application.Current.Exit();
            },
            WindowStateStore);
        WidgetHost.AttachServices(this);

        // Infinite: an installer download may take long; checks have their own timeout.
        _updateHttpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        Updates = new UpdateController(
            new UpdateService(_updateHttpClient),
            WindowStateStore,
            AppVersion.Of(typeof(AppServices).Assembly),
            InstallerLauncher.Launch,
            UiDispatcher);
        Updates.InstallerStarted += (_, _) => WindowManager.Quit();
    }

    public IUiDispatcher UiDispatcher { get; }
    public ILocalizer Localizer { get; }
    public IRuntimeInfoProvider RuntimeInfoProvider { get; }
    public IApiClient ApiClient { get; }
    public SummaryStore SummaryStore { get; }
    public WindowStateStore WindowStateStore { get; }
    public WidgetHost WidgetHost { get; }
    public WindowManager WindowManager { get; }
    public UpdateController Updates { get; }
    public UiActivity Activity { get; } = new();
    public PingTracerFocusRequests PingTracerFocus { get; } = new();
    public TracerouteHandoffRequests TracerouteHandoff { get; } = new();

    /// <summary>Raised on the UI thread after Settings saved pingmon.high_ping_ms.</summary>
    public event EventHandler<int>? HighPingLimitSaved;

    public void NotifyHighPingLimitSaved(int limitMs) => HighPingLimitSaved?.Invoke(this, limitMs);

    /// <summary>Starts listening to the backend and makes sure the tray process is running.</summary>
    public void StartShell()
    {
        TrayLink.EnsureRunning();
    }

    public SseClient CreateSseClient(string relativePath) =>
        new(RuntimeInfoProvider, _sseHttpClient, relativePath);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        _updateHttpClient.Dispose();
        SummaryStore.Dispose();
        RuntimeInfoProvider.Dispose();
        _apiHttpClient.Dispose();
        _sseHttpClient.Dispose();
    }
}
