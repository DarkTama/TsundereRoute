using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Services;

namespace TsundereRoute.UI.Services;

/// <summary>
/// Application-wide service composition root accessible to pages and future widget windows.
/// </summary>
public sealed class AppServices : IDisposable
{
    private readonly HttpClient _apiHttpClient;
    private readonly HttpClient _sseHttpClient;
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
            });
        WidgetHost.AttachServices(this);
        Notifications = new NotificationService(this);
    }

    public IUiDispatcher UiDispatcher { get; }
    public ILocalizer Localizer { get; }
    public IRuntimeInfoProvider RuntimeInfoProvider { get; }
    public IApiClient ApiClient { get; }
    public SummaryStore SummaryStore { get; }
    public WindowStateStore WindowStateStore { get; }
    public WidgetHost WidgetHost { get; }
    public WindowManager WindowManager { get; }
    public NotificationService Notifications { get; }
    public TrayController? Tray { get; private set; }

    /// <summary>Adds the tray icon and starts listening for notifications.</summary>
    public void StartShell()
    {
        Tray = new TrayController(this);
        Notifications.Start();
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
        Notifications.Dispose();
        Tray?.Dispose();
        SummaryStore.Dispose();
        RuntimeInfoProvider.Dispose();
        _apiHttpClient.Dispose();
        _sseHttpClient.Dispose();
    }
}
