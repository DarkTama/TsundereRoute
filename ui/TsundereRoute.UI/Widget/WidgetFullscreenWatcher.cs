using System.Runtime.InteropServices;
using System.Text;
using TsundereRoute.UI.Core.Widget;

namespace TsundereRoute.UI.Widget;

/// <summary>
/// Thin Win32 side of "hide in fullscreen apps": watches the foreground window and reports what it
/// sees as a <see cref="WidgetFullscreenInput"/>. All decisions live in <see cref="WidgetFullscreenGate"/>.
/// </summary>
internal sealed class WidgetFullscreenWatcher : IDisposable
{
    private const uint EventSystemForeground = 0x0003;
    private const uint EventObjectLocationChange = 0x800B;
    private const uint WineventOutOfContext = 0x0000;
    private const int ObjidWindow = 0;
    private const uint MonitorDefaultToNearest = 2;
    private const int GwlStyle = -16;
    private const long WsCaption = 0x00C00000L;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    private readonly Func<nint> _getWidgetHwnd;
    private readonly Action _onChanged;
    private readonly WinEventDelegate _callback;
    private nint _foregroundHook;
    private nint _locationHook;
    private nint _locationHookWindow;
    private bool _disposed;

    public WidgetFullscreenWatcher(Func<nint> getWidgetHwnd, Action onChanged)
    {
        _getWidgetHwnd = getWidgetHwnd;
        _onChanged = onChanged;
        _callback = OnWinEvent;
    }

    public bool IsRunning => _foregroundHook != 0;

    public void Start()
    {
        if (_disposed || IsRunning)
        {
            return;
        }

        // Out-of-context hooks are delivered on this (UI) thread through its message loop.
        _foregroundHook = SetWinEventHook(
            EventSystemForeground, EventSystemForeground, 0, _callback, 0, 0, WineventOutOfContext);
        HookForegroundLocation();
    }

    public void Stop()
    {
        if (_foregroundHook != 0)
        {
            _ = UnhookWinEvent(_foregroundHook);
            _foregroundHook = 0;
        }

        UnhookLocation();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }

    /// <summary>Reads the foreground window and the monitors. Cheap enough for a 1 s timer.</summary>
    public WidgetFullscreenInput Capture()
    {
        nint widget = _getWidgetHwnd();
        long widgetMonitor = widget != 0 ? MonitorFromWindow(widget, MonitorDefaultToNearest) : 0;
        nint foreground = GetForegroundWindow();
        if (foreground == 0 || foreground == widget || !GetWindowRect(foreground, out RECT rect))
        {
            return new WidgetFullscreenInput(false, false, 0, default, default, false, widgetMonitor);
        }

        nint monitor = MonitorFromWindow(foreground, MonitorDefaultToNearest);
        MONITORINFO info = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info))
        {
            return new WidgetFullscreenInput(false, false, 0, default, default, false, widgetMonitor);
        }

        PixelRect windowRect = new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        PixelRect monitorBounds = new(
            info.rcMonitor.Left,
            info.rcMonitor.Top,
            info.rcMonitor.Right - info.rcMonitor.Left,
            info.rcMonitor.Bottom - info.rcMonitor.Top);

        // Only classify (class name, process) when the window could be fullscreen at all.
        bool candidate = monitor == (nint)widgetMonitor &&
                         WidgetFullscreenGate.IsFullscreenOnWidgetMonitor(new WidgetFullscreenInput(
                             true, false, monitor, windowRect, monitorBounds, false, widgetMonitor));
        bool ignored = false;
        bool maximizedWithCaption = false;
        if (candidate)
        {
            ignored = IsIgnoredWindow(foreground);
            maximizedWithCaption = IsZoomed(foreground) && (GetWindowLongPtrW(foreground, GwlStyle) & WsCaption) == WsCaption;
        }

        return new WidgetFullscreenInput(
            true, ignored, monitor, windowRect, monitorBounds, maximizedWithCaption, widgetMonitor);
    }

    private static bool IsIgnoredWindow(nint hwnd)
    {
        StringBuilder className = new(256);
        _ = GetClassName(hwnd, className, className.Capacity);

        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        bool own = pid == (uint)Environment.ProcessId;
        string? processFile = own ? null : TryGetProcessImagePath(pid);

        return WidgetFullscreenWindowFilter.IsIgnored(className.ToString(), processFile, own);
    }

    private static string? TryGetProcessImagePath(uint pid)
    {
        nint process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == 0)
        {
            return null;
        }

        try
        {
            StringBuilder path = new(1024);
            int size = path.Capacity;
            return QueryFullProcessImageName(process, 0, path, ref size) ? path.ToString() : null;
        }
        finally
        {
            _ = CloseHandle(process);
        }
    }

    private void OnWinEvent(
        nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint idEventThread, uint eventTime)
    {
        if (_disposed)
        {
            return;
        }

        if (eventType == EventSystemForeground)
        {
            HookForegroundLocation();
            _onChanged();
            return;
        }

        if (eventType == EventObjectLocationChange && idObject == ObjidWindow && hwnd == _locationHookWindow)
        {
            _onChanged();
        }
    }

    // Location events of the foreground window only: the hook is limited to its thread, so the
    // flood of events from other windows and the cursor never reaches this process.
    private void HookForegroundLocation()
    {
        UnhookLocation();
        nint foreground = GetForegroundWindow();
        if (foreground == 0 || foreground == _getWidgetHwnd())
        {
            return;
        }

        uint thread = GetWindowThreadProcessId(foreground, out uint pid);
        if (thread == 0 || pid == (uint)Environment.ProcessId)
        {
            return;
        }

        _locationHookWindow = foreground;
        _locationHook = SetWinEventHook(
            EventObjectLocationChange, EventObjectLocationChange, 0, _callback, pid, thread, WineventOutOfContext);
    }

    private void UnhookLocation()
    {
        if (_locationHook != 0)
        {
            _ = UnhookWinEvent(_locationHook);
            _locationHook = 0;
        }

        _locationHookWindow = 0;
    }

    private delegate void WinEventDelegate(
        nint hWinEventHook, uint eventType, nint hwnd, int idObject, int idChild, uint idEventThread, uint dwmsEventTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(
        uint eventMin, uint eventMax, nint hmodWinEventProc, WinEventDelegate pfnWinEventProc,
        uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hWinEventHook);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(nint hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtrW(nint hWnd, int nIndex);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern nint OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(nint hProcess, uint dwFlags, StringBuilder lpExeName, ref int lpdwSize);
}
