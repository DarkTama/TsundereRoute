using Microsoft.UI.Xaml;
using TsundereRoute.UI.Core.Widget;
using TsundereRoute.UI.Widget;

namespace TsundereRoute.UI.Services;

/// <summary>
/// Manages the floating PingTracer widget window lifecycle and state persistence,
/// integrating with WindowManager so the app remains alive while the widget is open.
/// </summary>
public sealed class WidgetHost
{
    private AppServices? _services;
    private WidgetWindow? _widgetWindow;
    private bool _isOpen;
    private bool _suppressClosePersist;

    public bool IsOpen
    {
        get => _isOpen;
        private set
        {
            if (_isOpen == value)
            {
                return;
            }

            _isOpen = value;
            OpenStateChanged?.Invoke(this, _isOpen);
        }
    }

    public event EventHandler<bool>? OpenStateChanged;

    public void AttachServices(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    public void RestoreIfWasOpen()
    {
        if (_services is null || IsOpen)
        {
            return;
        }

        WidgetWindowState? saved = _services.WindowStateStore.LoadWidgetState();
        if (saved is { IsOpen: true })
        {
            Show();
        }
    }

    public void Toggle()
    {
        if (IsOpen)
        {
            Hide();
        }
        else
        {
            Show();
        }
    }

    public void Show()
    {
        if (_services is null)
        {
            IsOpen = true;
            return;
        }

        if (_widgetWindow is not null)
        {
            _widgetWindow.AppWindow.Show();
            _widgetWindow.Activate();
            _widgetWindow.EnsureAlwaysOnTop();
            IsOpen = true;
            _widgetWindow.PersistState(isOpen: true);
            return;
        }

        WidgetWindowState? saved = _services.WindowStateStore.LoadWidgetState();
        WidgetWindow window = new(_services, saved);
        window.Closed += OnWidgetWindowClosed;

        _widgetWindow = window;
        _services.WindowManager.RegisterWindow(window);
        IsOpen = true;

        window.Activate();
        window.EnsureAlwaysOnTop();
        window.PersistState(isOpen: true);
    }

    public void Hide()
    {
        if (_widgetWindow is null)
        {
            PersistClosedState();
            IsOpen = false;
            return;
        }

        WidgetWindow window = _widgetWindow;
        _widgetWindow = null;

        window.PersistState(isOpen: false);
        _suppressClosePersist = true;
        try
        {
            window.Closed -= OnWidgetWindowClosed;
            _services?.WindowManager.UnregisterWindow(window);
            window.Close();
        }
        finally
        {
            _suppressClosePersist = false;
        }

        IsOpen = false;
    }

    private void OnWidgetWindowClosed(object sender, WindowEventArgs args)
    {
        if (sender is WidgetWindow window)
        {
            window.Closed -= OnWidgetWindowClosed;
            if (ReferenceEquals(_widgetWindow, window))
            {
                _widgetWindow = null;
            }
        }

        if (!_suppressClosePersist)
        {
            PersistClosedState();
        }

        IsOpen = false;
    }

    private void PersistClosedState()
    {
        if (_services is null)
        {
            return;
        }

        WidgetWindowState existing = _services.WindowStateStore.LoadWidgetState() ?? new WidgetWindowState();
        _services.WindowStateStore.SaveWidgetState(existing with { IsOpen = false });
    }
}
