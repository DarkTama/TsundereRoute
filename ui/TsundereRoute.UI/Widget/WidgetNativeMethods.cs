using System.Runtime.InteropServices;

namespace TsundereRoute.UI.Widget;

internal static class WidgetNativeMethods
{
    internal const int DwmwaUseImmersiveDarkMode = 20;
    internal const int DwmwaWindowCornerPreference = 33;
    internal const int DwmwaBorderColor = 34;
    internal const int DwmwcpRound = 2;
    internal const uint DwmwaColorNone = 0xFFFFFFFE;

    internal const int GwlStyle = -16;
    internal const int GwlExStyle = -20;
    internal const nint WsDlgFrame = 0x00400000;
    internal const nint WsBorder = 0x00800000;
    internal const nint WsExTopMost = 0x00000008;
    internal const nint WsExLayered = 0x00080000;
    internal const uint LwaAlpha = 0x00000002;

    private static readonly nint HwndTopMost = new(-1);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT
    {
        public int X;
        public int Y;
    }

    internal static void ApplyRoundedCorners(nint hwnd, bool isDarkTheme)
    {
        if (hwnd == 0)
        {
            return;
        }

        // Remove legacy Win32 dialog/non-client frame so DWM does not draw a bright outer rim
        // while preserving Windows 11 DWM rounded corners and drop shadow.
        nint style = GetWindowLongPtrW(hwnd, GwlStyle);
        nint cleanedStyle = style & ~(WsDlgFrame | WsBorder);
        if (cleanedStyle != style)
        {
            _ = SetWindowLongPtrW(hwnd, GwlStyle, cleanedStyle);
            _ = SetWindowPos(hwnd, 0, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        }

        int darkMode = isDarkTheme ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int));

        int preference = DwmwcpRound;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int));

        uint borderColor = DwmwaColorNone;
        _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(uint));
    }

    internal static bool IsTopMost(nint hwnd)
    {
        if (hwnd == 0)
        {
            return false;
        }

        return (GetWindowLongPtrW(hwnd, GwlExStyle) & WsExTopMost) != 0;
    }

    internal static void EnsureTopMost(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        _ = SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    internal static void ApplyWindowOpacity(nint hwnd, int opacityPercent)
    {
        if (hwnd == 0)
        {
            return;
        }

        int clamped = Math.Clamp(opacityPercent, 20, 100);
        nint exStyle = GetWindowLongPtrW(hwnd, GwlExStyle);

        if (clamped >= 100)
        {
            if ((exStyle & WsExLayered) != 0)
            {
                _ = SetLayeredWindowAttributes(hwnd, 0, 255, LwaAlpha);
                _ = SetWindowLongPtrW(hwnd, GwlExStyle, exStyle & ~WsExLayered);
            }

            return;
        }

        if ((exStyle & WsExLayered) == 0)
        {
            _ = SetWindowLongPtrW(hwnd, GwlExStyle, exStyle | WsExLayered);
        }

        byte alpha = (byte)Math.Clamp((int)Math.Round(255.0 * clamped / 100.0), 1, 255);
        _ = SetLayeredWindowAttributes(hwnd, 0, alpha, LwaAlpha);
    }

    internal static double GetDpiScale(nint hwnd)
    {
        if (hwnd == 0)
        {
            return 1.0;
        }

        uint dpi = GetDpiForWindow(hwnd);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    internal static bool TryGetCursorPos(out POINT point) => GetCursorPos(out point);

    /// <summary>Shows the window without activating it, so a fullscreen app keeps the focus.</summary>
    internal static void ShowNoActivate(nint hwnd)
    {
        if (hwnd != 0)
        {
            _ = ShowWindow(hwnd, SwShowNoActivate);
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref uint pvAttribute, int cbAttribute);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtrW(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    private const int SwShowNoActivate = 4;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        nint hWnd,
        nint hWndInsertAfter,
        int X,
        int Y,
        int cx,
        int cy,
        uint uFlags);
}
