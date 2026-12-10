using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace TsundereRoute.UI.Services;

/// <summary>
/// Tracks open windows and coordinates application lifetime with WidgetHost.
/// Closing MainWindow does not exit the app if the floating widget (or another tracked window) is open.
/// </summary>
public sealed class WindowManager : IDisposable
{
    private const int SwRestore = 9;

    private readonly Func<MainWindow> _mainWindowFactory;
    private readonly WidgetHost _widgetHost;
    private readonly Action _exitApplication;
    private readonly HashSet<Window> _trackedWindows = [];

    private MainWindow? _mainWindow;
    private bool _isMainWindowVisible;
    private bool _isShuttingDown;

    public WindowManager(
        Func<MainWindow> mainWindowFactory,
        WidgetHost widgetHost,
        Action exitApplication)
    {
        _mainWindowFactory = mainWindowFactory ?? throw new ArgumentNullException(nameof(mainWindowFactory));
        _widgetHost = widgetHost ?? throw new ArgumentNullException(nameof(widgetHost));
        _exitApplication = exitApplication ?? throw new ArgumentNullException(nameof(exitApplication));

        _widgetHost.OpenStateChanged += OnWidgetOpenStateChanged;
    }

    public MainWindow? MainWindow => _mainWindow;

    public int OpenWindowCount => _trackedWindows.Count + (_isMainWindowVisible ? 1 : 0) + (_widgetHost.IsOpen ? 1 : 0);

    public void RegisterWindow(Window window)
    {
        if (!_trackedWindows.Add(window))
        {
            return;
        }

        window.Closed += OnTrackedWindowClosed;
    }

    public void UnregisterWindow(Window window)
    {
        if (_trackedWindows.Remove(window))
        {
            window.Closed -= OnTrackedWindowClosed;
            ExitIfNothingOpen();
        }
    }

    public void ShowMainWindow(string? pageKey = null)
    {
        if (_mainWindow is null)
        {
            _mainWindow = _mainWindowFactory();
            _mainWindow.AppWindow.Closing += OnMainWindowClosing;
            _mainWindow.Closed += OnMainWindowClosed;
        }

        if (!string.IsNullOrWhiteSpace(pageKey))
        {
            _mainWindow.NavigateTo(pageKey);
        }

        _isMainWindowVisible = true;
        _mainWindow.AppWindow.Show();
        _mainWindow.Activate();
        BringToForeground(_mainWindow);
    }

    public void ToggleWidget()
    {
        _widgetHost.Toggle();
        ExitIfNothingOpen();
    }

    private void OnMainWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isShuttingDown)
        {
            return;
        }

        _mainWindow?.SaveBounds();

        // If the floating widget or another window is still open, hide MainWindow instead of destroying
        // the XAML message loop so the app stays alive and can reopen MainWindow immediately on --show.
        if (_widgetHost.IsOpen || _trackedWindows.Count > 0)
        {
            args.Cancel = true;
            _isMainWindowVisible = false;
            sender.Hide();
        }
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        if (_mainWindow is not null)
        {
            _mainWindow.AppWindow.Closing -= OnMainWindowClosing;
            _mainWindow.Closed -= OnMainWindowClosed;
            _mainWindow = null;
        }

        _isMainWindowVisible = false;
        ExitIfNothingOpen();
    }

    private void OnTrackedWindowClosed(object sender, WindowEventArgs args)
    {
        if (sender is Window window)
        {
            _trackedWindows.Remove(window);
            window.Closed -= OnTrackedWindowClosed;
        }

        ExitIfNothingOpen();
    }

    private void OnWidgetOpenStateChanged(object? sender, bool isOpen)
    {
        if (!isOpen)
        {
            ExitIfNothingOpen();
        }
    }

    private void ExitIfNothingOpen()
    {
        if (_isShuttingDown)
        {
            return;
        }

        if (_isMainWindowVisible || _widgetHost.IsOpen || _trackedWindows.Count > 0)
        {
            return;
        }

        _isShuttingDown = true;

        if (_mainWindow is not null)
        {
            MainWindow windowToClose = _mainWindow;
            _mainWindow = null;
            windowToClose.AppWindow.Closing -= OnMainWindowClosing;
            windowToClose.Closed -= OnMainWindowClosed;
            windowToClose.Close();
        }

        _exitApplication();
    }

    private static void BringToForeground(Window window)
    {
        nint hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == 0)
        {
            return;
        }

        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, SwRestore);
        }

        SetForegroundWindow(hwnd);
    }

    public void Dispose()
    {
        _widgetHost.OpenStateChanged -= OnWidgetOpenStateChanged;
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);
}
