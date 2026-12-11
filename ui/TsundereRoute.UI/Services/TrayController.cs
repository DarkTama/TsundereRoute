using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Tray;

namespace TsundereRoute.UI.Services;

/// <summary>Keeps the tray icon and its menu in step with the backend.</summary>
public sealed class TrayController : IDisposable
{
    private readonly AppServices _services;
    private readonly TrayIcon _icon = new();
    private readonly DispatcherQueue _queue = DispatcherQueue.GetForCurrentThread();
    private bool _isAdmin = true;
    private bool _wasConnected;
    private bool _disposed;

    public TrayController(AppServices services)
    {
        _services = services;
        _icon.MenuProvider = BuildMenu;
        _icon.Activated += OnActivated;
        _icon.CloseRequested += OnCloseRequested;
        _services.SummaryStore.PropertyChanged += OnSummaryChanged;
        _services.Localizer.LanguageChanged += OnLanguageChanged;
        Refresh();
    }

    /// <summary>Fallback for systems without app notifications.</summary>
    public void ShowBalloon(string title, string body) => _icon.ShowBalloon(title, body);

    private TrayPresentation Present() => TrayPresentation.Build(
        _services.SummaryStore.Summary,
        _services.SummaryStore.ConnectionState is ConnectionState.Connected or ConnectionState.Connecting,
        _isAdmin,
        _services.Localizer);

    private void Refresh()
    {
        TrayPresentation presentation = Present();
        _icon.Update(presentation.State, presentation.Tooltip);
    }

    private IReadOnlyList<TrayMenuItem> BuildMenu()
    {
        ILocalizer loc = _services.Localizer;
        SummarySnapshot? summary = _services.SummaryStore.Summary;
        bool connected = _services.SummaryStore.IsConnected;
        string? mode = connected ? summary?.Mode : null;

        TrayMenuItem ModeItem(string text, string value) =>
            new(text, () => _ = SetModeAsync(value), connected, mode == value);

        TrayMenuItem[] modes = new TrayMenuItem[]
        {
            ModeItem(loc["Tray.Mode.Auto"], LinkMode.Auto),
            ModeItem(loc.Format("Tray.Mode.Primary", summary?.PrimaryName ?? string.Empty), LinkMode.ForcePrimary),
            ModeItem(loc.Format("Tray.Mode.Secondary", summary?.SecondaryName ?? string.Empty), LinkMode.ForceSecondary)
        };

        // Without a primary adapter there is nothing to switch between.
        TrayMenuItem[] modeSection = summary?.WifiOnly == true
            ? Array.Empty<TrayMenuItem>()
            : new TrayMenuItem[] { new(loc["Tray.Mode"], Children: modes), TrayMenuItem.Separator };

        // Arrays, not collection expressions: CsWinRT1032 rejects those here.
        var head = new TrayMenuItem[]
        {
            new(Present().Status, Enabled: false),
            TrayMenuItem.Separator,
            new(loc["Tray.Open"], () => _services.WindowManager.ShowMainWindow()),
            new(loc["Tray.Widget"], _services.WindowManager.ToggleWidget),
            TrayMenuItem.Separator,
        };
        var tail = new TrayMenuItem[] { new(loc["Tray.Quit"], PostQuit) };
        return head.Concat(modeSection).Concat(tail).ToArray();
    }

    private async Task SetModeAsync(string mode)
    {
        try
        {
            await _services.ApiClient.SetModeAsync(mode);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Tray: set mode failed: {ex.Message}");
        }
    }

    private async Task LoadAdminStateAsync()
    {
        try
        {
            HealthResponse health = await _services.ApiClient.GetHealthAsync();
            _services.UiDispatcher.TryEnqueue(() =>
            {
                if (!_disposed)
                {
                    _isAdmin = health.IsAdmin;
                    Refresh();
                }
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Tray: health check failed: {ex.Message}");
        }
    }

    private void OnSummaryChanged(object? sender, PropertyChangedEventArgs e)
    {
        bool connected = _services.SummaryStore.IsConnected;
        if (connected && !_wasConnected)
        {
            _ = LoadAdminStateAsync();
        }

        _wasConnected = connected;
        Refresh();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Refresh();

    private void OnActivated(object? sender, EventArgs e) => _services.WindowManager.ShowMainWindow();

    private void OnCloseRequested(object? sender, EventArgs e) => PostQuit();

    // Posted (IUiDispatcher would run it inline) so the tray's window procedure
    // returns before the app tears its window down.
    private void PostQuit() => _queue.TryEnqueue(() => _services.WindowManager.Quit());

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _services.SummaryStore.PropertyChanged -= OnSummaryChanged;
        _services.Localizer.LanguageChanged -= OnLanguageChanged;
        _icon.Dispose();
    }
}
