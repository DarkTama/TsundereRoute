using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;
using TsundereRoute.UI.Core.Tray;

namespace TsundereRoute.Tray;

/// <summary>
/// Shows Windows toasts through the built-in WinRT API (no Windows App SDK). Needs the
/// process AppUserModelID to match the installer's Start Menu shortcut. Clicks come back
/// while this process runs, as foreground activations.
/// </summary>
internal sealed class ToastPresenter
{
    private const int KeptToasts = 16;

    private readonly List<ToastNotification> _live = [];
    private ToastNotifier? _notifier;

    /// <summary>Raised on a thread-pool thread with the clicked element's arguments.</summary>
    public event Action<string>? Activated;

    /// <summary>False when the toast API failed (the caller falls back to a balloon).</summary>
    public bool Show(string toastXml)
    {
        try
        {
            XmlDocument document = new();
            document.LoadXml(toastXml);
            ToastNotification toast = new(document);
            toast.Activated += (_, args) =>
                Activated?.Invoke((args as ToastActivatedEventArgs)?.Arguments ?? string.Empty);

            _notifier ??= ToastNotificationManager.CreateToastNotifier(TrayProcessInfo.AppUserModelId);
            _notifier.Show(toast);

            // The activation handler lives on the toast object; keep recent ones reachable.
            _live.Add(toast);
            if (_live.Count > KeptToasts)
            {
                _live.RemoveAt(0);
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
