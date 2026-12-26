using System.ComponentModel;
using TsundereRoute.Tray.Native;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Notifications;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Tray;
using TsundereRoute.UI.Core.Updates;

namespace TsundereRoute.Tray;

/// <summary>
/// The always-on part of TsundereRoute: tray icon and menu, toasts, update checks.
/// It starts the WinUI process on demand and talks to the backend on its own.
/// </summary>
internal sealed class TrayApp : IDisposable
{
    private const nuint PollTimerId = 1;

    private readonly TrayWindow _window = new();
    private readonly ToastPresenter _toasts = new();
    private readonly HttpClient _apiHttp = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly HttpClient _sseHttp = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient _updateHttp = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly CancellationTokenSource _lifetime = new();
    private readonly WindowStateStore _store = new();
    private readonly Localizer _loc;
    private readonly RuntimeInfoProvider _runtime = new();
    private readonly ApiClient _api;
    private readonly SummaryStore _summary;
    private readonly UpdateController _updates;
    private readonly TrayNotificationCoordinator _notifications;
    private readonly bool _startedByUi;
    private readonly TrayCommand _initialCommand;
    private bool _isAdmin = true;
    private bool _wasConnected;
    private bool _balloonOpensAbout;
    private bool _disposed;

    public TrayApp(bool startedByUi, TrayCommand initialCommand)
    {
        _startedByUi = startedByUi;
        _initialCommand = initialCommand;

        _loc = new Localizer(_window);
        _api = new ApiClient(_runtime, _apiHttp);
        _summary = new SummaryStore(
            _api,
            _runtime,
            new SseClient(_runtime, _sseHttp, "/api/summary/stream"),
            _window,
            _loc);

        NotificationGate gate = new(new ShellUserNotificationStateProvider(), _loc)
        {
            HoldDuringFullscreen = _store.LoadNotificationPreferences().HoldDuringFullscreen
        };
        _notifications = new TrayNotificationCoordinator(
            gate,
            IsSessionInUse,
            () => _summary.Summary,
            () => _summary.TsundereQuotesEnabled,
            ShowNotification);

        _updates = new UpdateController(
            new UpdateService(_updateHttp),
            _store,
            VersionText(),
            // Installing happens in the UI ("Update now" opens it on the About page).
            _ => false,
            _window);

        _window.MenuProvider = BuildMenu;
        _window.MenuCommand += Execute;
        _window.Activated += () => Execute(TrayCommand.OpenMain);
        _window.BalloonClicked += OnBalloonClicked;
        _window.CloseRequested += () => Execute(TrayCommand.QuitAll);
        _window.CommandLineReceived += OnCommandLine;
        _window.TimerTick += OnTimer;
        _toasts.Activated += OnToastActivated;
        _summary.PropertyChanged += OnSummaryChanged;
        _loc.LanguageChanged += (_, _) => RefreshIcon();
        _summary.NotificationReceived += (_, notification) =>
            _window.TryEnqueue(() => OnNotification(notification));
        _updates.UpdateFound += (_, release) => ShowUpdateToast(release.Version);
    }

    public int Run()
    {
        MigrateAutostart();
        RefreshIcon();
        _summary.Start();
        _ = _updates.RunScheduleAsync(_lifetime.Token);

        if (TrayStartupPlan.ShouldRestoreWidget(_startedByUi, _store.LoadWidgetState() is { IsOpen: true }))
        {
            UiLauncher.Launch("--restore-widget");
        }

        Execute(_initialCommand);
        return _window.Run();
    }

    private static string VersionText()
    {
        string text = BuildInfo.Version;
        int metadata = text.IndexOf('+', StringComparison.Ordinal);
        return metadata >= 0 ? text[..metadata] : text;
    }

    // Earlier releases signed in through the UI exe; point that entry at this process.
    private static void MigrateAutostart()
    {
        try
        {
            if (Environment.ProcessPath is { } path)
            {
                StartupMigration.MigrateToTray(new RegistryRunKeyStore(), path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Not critical: the entry keeps working through the old UI exe's hand-over.
        }
    }

    public void Execute(TrayCommand command)
    {
        switch (command.Kind)
        {
            case TrayCommandKind.Open:
            case TrayCommandKind.ToggleWidget:
            case TrayCommandKind.UpdateNow:
                UiLauncher.Launch(command.ToUiArguments()!);
                break;
            case TrayCommandKind.Quit:
                QuitAll();
                break;
            case TrayCommandKind.Refresh:
                ReloadPreferences();
                break;
            case TrayCommandKind.SetMode when command.Argument is { } mode:
                _ = SetModeAsync(mode);
                break;
        }
    }

    private void OnCommandLine(string[] args) => Execute(TrayCommand.Parse(args));

    // The UI saved settings: language and quotes live in the backend config, the
    // fullscreen hold in ui-state.json.
    private void ReloadPreferences()
    {
        _notifications.HoldDuringFullscreen = _store.LoadNotificationPreferences().HoldDuringFullscreen;
        _ = _summary.RefreshConfigAsync();
        _notifications.Poll();
        SyncPollTimer();
    }

    private void QuitAll()
    {
        _ = Task.Run(() =>
        {
            if (UiLauncher.IsUiRunning())
            {
                UiLauncher.Launch("--quit");
                UiLauncher.WaitForUiExit(TimeSpan.FromSeconds(8));
            }

            _window.TryEnqueue(_window.Exit);
        });
    }

    private async Task SetModeAsync(string mode)
    {
        try
        {
            await _api.SetModeAsync(mode).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ApiException or BackendNotRunningException or HttpRequestException or TaskCanceledException)
        {
            // The icon keeps showing the real mode; there is no window to report to.
        }
    }

    private IReadOnlyList<TrayMenuItem> BuildMenu() => TrayMenuBuilder.Build(
        _loc,
        _summary.Summary,
        _summary.IsConnected,
        Present(),
        _updates.Available?.Version);

    private TrayPresentation Present() => TrayPresentation.Build(
        _summary.Summary,
        _summary.ConnectionState is ConnectionState.Connected or ConnectionState.Connecting,
        _isAdmin,
        _loc);

    private void RefreshIcon()
    {
        TrayPresentation presentation = Present();
        _window.UpdateIcon(presentation.State, presentation.Tooltip);
    }

    private void OnSummaryChanged(object? sender, PropertyChangedEventArgs e)
    {
        bool connected = _summary.IsConnected;
        if (connected && !_wasConnected)
        {
            _ = LoadAdminStateAsync();
        }

        _wasConnected = connected;
        RefreshIcon();
    }

    private async Task LoadAdminStateAsync()
    {
        try
        {
            HealthResponse health = await _api.GetHealthAsync().ConfigureAwait(false);
            _window.TryEnqueue(() =>
            {
                if (!_disposed)
                {
                    _isAdmin = health.IsAdmin;
                    RefreshIcon();
                }
            });
        }
        catch (Exception ex) when (ex is ApiException or BackendNotRunningException or HttpRequestException or TaskCanceledException)
        {
            // Asked again after the next reconnect.
        }
    }

    private void OnNotification(BackendNotification notification)
    {
        if (_disposed)
        {
            return;
        }

        _notifications.OnNotification(notification);
        SyncPollTimer();
    }

    private void OnTimer(nuint id)
    {
        if (id == PollTimerId)
        {
            _notifications.Poll();
            SyncPollTimer();
        }
    }

    private void SyncPollTimer()
    {
        if (_notifications.NeedsPolling)
        {
            _window.StartTimer(PollTimerId, NotificationGate.DefaultPollInterval);
        }
        else
        {
            _window.StopTimer(PollTimerId);
        }
    }

    // Toasts keep their buttons; a balloon (no buttons) is only the fallback if the toast API throws.
    private void ShowNotification(BackendNotification notification)
    {
        if (_toasts.Show(ToastXmlBuilder.ForNotification(notification)))
        {
            return;
        }

        (string title, string body) = BalloonText.For(notification);
        _balloonOpensAbout = false;
        _window.ShowBalloon(title, body);
    }

    private void ShowUpdateToast(string version)
    {
        if (_disposed || !IsSessionInUse())
        {
            return;
        }

        string title = _loc.Format("Update.Toast.Title", version);
        string body = _loc["Update.Toast.Body"];
        if (_toasts.Show(ToastXmlBuilder.ForUpdate(title, body, _loc["Update.UpdateNow"])))
        {
            return;
        }

        _balloonOpensAbout = true;
        _window.ShowBalloon(title, body);
    }

    private void OnToastActivated(string arguments) =>
        _window.TryEnqueue(() =>
        {
            ToastActivation activation = ToastActions.Route(arguments);
            switch (activation.Kind)
            {
                case ToastActivationKind.OpenAbout:
                    Execute(TrayCommand.OpenPage("about"));
                    break;
                case ToastActivationKind.UpdateNow:
                    Execute(TrayCommand.InstallUpdate);
                    break;
                case ToastActivationKind.BackendAction:
                    _ = RunBackendActionAsync(activation.Command!, activation.Ssid);
                    break;
                default:
                    Execute(TrayCommand.OpenMain);
                    break;
            }
        });

    private async Task RunBackendActionAsync(string command, string? ssid)
    {
        try
        {
            await _api.ExecuteActionAsync(command, ssid).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ApiException or BackendNotRunningException or HttpRequestException or TaskCanceledException)
        {
            // The backend is gone or refused; the dashboard shows the real state.
        }
    }
    private void OnBalloonClicked() =>
        Execute(_balloonOpensAbout ? TrayCommand.OpenPage("about") : TrayCommand.OpenMain);

    // The backend serves the console user; a user switched away must not collect
    // toasts about someone else's session.
    private static bool IsSessionInUse()
    {
        bool known = NativeMethods.ProcessIdToSessionId((uint)Environment.ProcessId, out uint session);
        return !known
            || session == NativeMethods.WTSGetActiveConsoleSessionId()
            || NativeMethods.GetSystemMetrics(NativeMethods.SmRemoteSession) != 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        _summary.Dispose();
        _runtime.Dispose();
        _window.Dispose();
        _updateHttp.Dispose();
        _apiHttp.Dispose();
        _sseHttp.Dispose();
    }
}
