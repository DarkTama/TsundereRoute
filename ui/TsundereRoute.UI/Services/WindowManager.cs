using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace TsundereRoute.UI.Services;

/// <summary>
/// Owns the main window. The app lives in the tray: closing windows hides them,
/// and only Quit ends the process.
/// </summary>
public sealed class WindowManager
{
    private const int SwRestore = 9;

    private readonly Func<MainWindow> _mainWindowFactory;
    private readonly WidgetHost _widgetHost;
    private readonly Action _exitApplication;

    private MainWindow? _mainWindow;
    private bool _isShuttingDown;

    public WindowManager(
        Func<MainWindow> mainWindowFactory,
        WidgetHost widgetHost,
        Action exitApplication)
    {
        _mainWindowFactory = mainWindowFactory ?? throw new ArgumentNullException(nameof(mainWindowFactory));
        _widgetHost = widgetHost ?? throw new ArgumentNullException(nameof(widgetHost));
        _exitApplication = exitApplication ?? throw new ArgumentNullException(nameof(exitApplication));
    }

    public MainWindow? MainWindow => _mainWindow;

    public void ShowMainWindow(string? pageKey = null)
    {
        if (_isShuttingDown)
        {
            return;
        }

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

        _mainWindow.AppWindow.Show();
        _mainWindow.Activate();
        BringToForeground(_mainWindow);
    }

    public void ToggleWidget()
    {
        if (!_isShuttingDown)
        {
            _widgetHost.Toggle();
        }
    }

    /// <summary>Closes the UI; the backend service keeps running.</summary>
    public void Quit()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;
        _widgetHost.Shutdown();

        if (_mainWindow is not null)
        {
            MainWindow window = _mainWindow;
            window.SaveBounds();
            window.Close();
        }

        _exitApplication();
    }

    private void OnMainWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_isShuttingDown)
        {
            return;
        }

        _mainWindow?.SaveBounds();
        args.Cancel = true;
        sender.Hide();
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        if (_mainWindow is not null)
        {
            _mainWindow.AppWindow.Closing -= OnMainWindowClosing;
            _mainWindow.Closed -= OnMainWindowClosed;
            _mainWindow = null;
        }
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

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);
}
