using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Tray;
using WinRT.Interop;

namespace TsundereRoute.UI.Services;

/// <summary>
/// Owns the main window. The app lives in the tray: closing the main window really
/// destroys it (freeing its page tree) and the tray re-creates it on demand;
/// only Quit ends the process.
/// </summary>
public sealed class WindowManager
{
    private const int SwRestore = 9;

    private readonly Func<MainWindow> _mainWindowFactory;
    private readonly WidgetHost _widgetHost;
    private readonly Action _exitApplication;
    private readonly WindowStateStore _store;
    private readonly DispatcherQueue _queue = DispatcherQueue.GetForCurrentThread();

    private MainWindow? _mainWindow;
    private string? _lastPageKey;
    private bool _isShuttingDown;

    public WindowManager(
        Func<MainWindow> mainWindowFactory,
        WidgetHost widgetHost,
        Action exitApplication,
        WindowStateStore store)
    {
        _mainWindowFactory = mainWindowFactory ?? throw new ArgumentNullException(nameof(mainWindowFactory));
        _widgetHost = widgetHost ?? throw new ArgumentNullException(nameof(widgetHost));
        _exitApplication = exitApplication ?? throw new ArgumentNullException(nameof(exitApplication));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _widgetHost.Closed += OnWidgetClosed;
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

            // Reopen where the user left off, as the old hide-only window did.
            if (string.IsNullOrWhiteSpace(pageKey))
            {
                pageKey = _lastPageKey ?? _store.LoadLastPage();
            }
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
            SaveLastPage(window.CurrentPageKey);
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

        // Let the close go through: the window and its pages are released.
        if (_mainWindow is not null)
        {
            _mainWindow.SaveBounds();
            _lastPageKey = _mainWindow.CurrentPageKey;
            SaveLastPage(_lastPageKey);
        }
    }

    // Kept on disk too: the process ends when the last window closes, and the
    // next start should reopen on the same page.
    private void SaveLastPage(string? pageKey)
    {
        if (!string.IsNullOrWhiteSpace(pageKey))
        {
            _store.SaveLastPage(pageKey);
        }
    }

    private void OnWidgetClosed() => EvaluateExit();

    /// <summary>Ends the process when neither the main window nor the widget is open.</summary>
    public void EvaluateExit()
    {
        if (!UiExitPolicy.ShouldExit(_mainWindow is not null, _widgetHost.IsOpen, _isShuttingDown))
        {
            return;
        }

        // Posted: this runs inside a window's Closed handler.
        _queue.TryEnqueue(() =>
        {
            if (UiExitPolicy.ShouldExit(_mainWindow is not null, _widgetHost.IsOpen, _isShuttingDown))
            {
                Quit();
            }
        });
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        if (_mainWindow is not null)
        {
            _mainWindow.AppWindow.Closing -= OnMainWindowClosing;
            _mainWindow.Closed -= OnMainWindowClosed;
            _mainWindow = null;

            if (UiExitPolicy.ShouldExit(false, _widgetHost.IsOpen, _isShuttingDown))
            {
                EvaluateExit();
            }
            else if (!_isShuttingDown)
            {
                // The widget keeps the process alive: give the closed window's memory back.
                TrimMemory();
            }
        }
    }

    // The closed window's page tree is garbage now; collect it and give the
    // freed pages back to the OS once instead of waiting for the next GC.
    private static void TrimMemory()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect();
            EmptyWorkingSet(Process.GetCurrentProcess().Handle);
        });
    }

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(nint hProcess);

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
