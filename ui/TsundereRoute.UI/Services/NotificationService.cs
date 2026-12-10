using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Services;

/// <summary>
/// Shows the backend's notifications as Windows toasts and turns their buttons
/// into API calls.
/// </summary>
public sealed class NotificationService : IDisposable
{
    private const string ActionKey = "action";
    private const string SsidKey = "ssid";
    private const string OpenAction = "open";
    private const string UpdateAction = "update-now";
    private const int SmRemoteSession = 0x1000;

    private readonly AppServices _services;
    private bool _registered;
    private bool _disposed;

    public NotificationService(AppServices services)
    {
        _services = services;
    }

    public void Start()
    {
        try
        {
            if (AppNotificationManager.IsSupported())
            {
                // Subscribe before Register so a launching click is not lost.
                AppNotificationManager.Default.NotificationInvoked += OnNotificationInvoked;
                AppNotificationManager.Default.Register();
                _registered = true;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"App notifications unavailable: {ex.Message}");
        }

        _services.SummaryStore.NotificationReceived += OnNotificationReceived;
    }

    /// <summary>Handles a toast click, including the one that launched the app.</summary>
    public void Handle(AppNotificationActivatedEventArgs args)
    {
        IDictionary<string, string> arguments = args.Arguments;
        string? action = arguments.TryGetValue(ActionKey, out string? value) ? value : null;
        string? ssid = arguments.TryGetValue(SsidKey, out string? target) ? target : null;
        string? command = NotificationActions.ToApiCommand(action);

        _services.UiDispatcher.TryEnqueue(() =>
        {
            if (action == UpdateAction)
            {
                _services.WindowManager.ShowMainWindow("about");
                _ = _services.Updates.DownloadAndInstallAsync();
            }
            else if (command is null)
            {
                _services.WindowManager.ShowMainWindow();
            }
            else
            {
                _ = ExecuteAsync(command, ssid);
            }
        });
    }

    /// <summary>Toast for a newer release, with an "Update now" button.</summary>
    public void ShowUpdate(string version)
    {
        if (_disposed || !IsSessionInUse())
        {
            return;
        }

        string title = _services.Localizer.Format("Update.Toast.Title", version);
        string body = _services.Localizer["Update.Toast.Body"];
        if (!_registered)
        {
            _services.Tray?.ShowBalloon(title, body);
            return;
        }

        try
        {
            AppNotificationManager.Default.Show(new AppNotificationBuilder()
                .AddArgument(ActionKey, OpenAction)
                .AddText(title)
                .AddText(body)
                .AddButton(new AppNotificationButton(_services.Localizer["Update.UpdateNow"])
                    .AddArgument(ActionKey, UpdateAction))
                .BuildNotification());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Update toast failed: {ex.Message}");
            _services.Tray?.ShowBalloon(title, body);
        }
    }

    private async Task ExecuteAsync(string command, string? ssid)
    {
        try
        {
            await _services.ApiClient.ExecuteActionAsync(command, ssid);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Notification action {command} failed: {ex.Message}");
        }
    }

    private void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args) =>
        Handle(args);

    private void OnNotificationReceived(object? sender, BackendNotification notification)
    {
        _services.UiDispatcher.TryEnqueue(() =>
        {
            if (!_disposed && IsSessionInUse())
            {
                Show(notification);
            }
        });
    }

    private void Show(BackendNotification notification)
    {
        if (!_registered)
        {
            ShowBalloon(notification);
            return;
        }

        try
        {
            AppNotificationBuilder builder = new AppNotificationBuilder()
                .AddArgument(ActionKey, OpenAction)
                .AddText(notification.Title)
                .AddText(notification.Body);

            if (!string.IsNullOrWhiteSpace(notification.Quote))
            {
                builder.AddText(notification.Quote);
            }

            if (!string.IsNullOrEmpty(notification.Action))
            {
                AppNotificationButton accept = new AppNotificationButton(notification.ActionLabel ?? notification.Action)
                    .AddArgument(ActionKey, notification.Action);
                if (!string.IsNullOrEmpty(notification.Ssid))
                {
                    accept.AddArgument(SsidKey, notification.Ssid);
                }

                builder.AddButton(accept);
                if (!string.IsNullOrEmpty(notification.DismissLabel))
                {
                    builder.AddButton(new AppNotificationButton(notification.DismissLabel)
                        .AddArgument(ActionKey, NotificationActions.Dismiss));
                }
            }

            AppNotificationManager.Default.Show(builder.BuildNotification());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Toast failed: {ex.Message}");
            ShowBalloon(notification);
        }
    }

    private void ShowBalloon(BackendNotification notification) =>
        _services.Tray?.ShowBalloon(
            notification.Title,
            string.IsNullOrWhiteSpace(notification.Quote)
                ? notification.Body
                : $"{notification.Body}\n{notification.Quote}");

    // The backend serves the console user; a user switched away must not collect
    // toasts about someone else's session.
    private static bool IsSessionInUse()
    {
        using Process process = Process.GetCurrentProcess();
        return (uint)process.SessionId == WTSGetActiveConsoleSessionId() || GetSystemMetrics(SmRemoteSession) != 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _services.SummaryStore.NotificationReceived -= OnNotificationReceived;
        if (_registered)
        {
            try
            {
                AppNotificationManager.Default.NotificationInvoked -= OnNotificationInvoked;
                AppNotificationManager.Default.Unregister();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Notification unregister failed: {ex.Message}");
            }
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
