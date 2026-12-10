using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using TsundereRoute.UI.Core.Tray;

namespace TsundereRoute.UI.Services;

/// <summary>One entry of the tray context menu.</summary>
internal sealed record TrayMenuItem(
    string Text,
    Action? Invoke = null,
    bool Enabled = true,
    bool Checked = false,
    IReadOnlyList<TrayMenuItem>? Children = null)
{
    public static TrayMenuItem Separator { get; } = new(string.Empty);
}

/// <summary>
/// A notification-area icon (Shell_NotifyIcon) with its own hidden window. It
/// must be created on the UI thread, whose message loop drives it.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const uint IconId = 1;
    private const uint CallbackMessage = 0x8000 + 1; // WM_APP + 1

    private const uint WmNull = 0x0000;
    private const uint WmClose = 0x0010;
    private const uint WmSettingChange = 0x001A;
    private const uint WmDisplayChange = 0x007E;
    private const uint WmContextMenu = 0x007B;
    private const uint NinSelect = 0x0400;
    private const uint NinKeySelect = 0x0401;
    private const uint NinBalloonUserClick = 0x0405;

    private const uint NimAdd = 0;
    private const uint NimModify = 1;
    private const uint NimDelete = 2;
    private const uint NimSetVersion = 4;
    private const uint NotifyIconVersion4 = 4;

    private const uint NifMessage = 0x01;
    private const uint NifIcon = 0x02;
    private const uint NifTip = 0x04;
    private const uint NifInfo = 0x10;
    private const uint NifShowTip = 0x80;

    private const uint MfString = 0x0000;
    private const uint MfGrayed = 0x0001;
    private const uint MfChecked = 0x0008;
    private const uint MfPopup = 0x0010;
    private const uint MfSeparator = 0x0800;
    private const uint TpmRightButton = 0x0002;
    private const uint TpmReturnCmd = 0x0100;

    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x0010;

    private readonly WndProcDelegate _wndProc;
    private readonly string _className = "TsundereRoute.Tray." + Environment.ProcessId;
    private readonly uint _taskbarCreated;
    private nint _window;
    private nint _icon;
    private string _iconKey = string.Empty;
    private string _tooltip = "TsundereRoute";
    private TrayIconState _state = TrayIconState.Idle;
    private bool _disposed;

    public TrayIcon()
    {
        _wndProc = WindowProc;
        nint module = GetModuleHandle(null);
        WndClassEx wc = new()
        {
            Size = (uint)Marshal.SizeOf<WndClassEx>(),
            WndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            Instance = module,
            ClassName = _className
        };
        RegisterClassEx(ref wc);

        // A hidden top-level window (not message-only) so it receives broadcasts.
        _window = CreateWindowEx(0, _className, "TsundereRoute", 0, 0, 0, 0, 0, 0, 0, module, 0);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        LoadCurrentIcon();
        Add();
    }

    /// <summary>Left click or keyboard activation.</summary>
    public event EventHandler? Activated;

    /// <summary>Something asked the app to close (installer, task manager).</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Builds the menu each time it opens.</summary>
    public Func<IReadOnlyList<TrayMenuItem>>? MenuProvider { get; set; }

    public void Update(TrayIconState state, string tooltip)
    {
        if (_disposed)
        {
            return;
        }

        _state = state;
        _tooltip = tooltip;
        LoadCurrentIcon();
        NotifyIconData data = CreateData(NifIcon | NifTip | NifShowTip);
        if (!Shell_NotifyIcon(NimModify, ref data))
        {
            // The taskbar was not ready when we first added the icon.
            Add();
        }
    }

    public void ShowBalloon(string title, string body)
    {
        if (_disposed)
        {
            return;
        }

        NotifyIconData data = CreateData(NifInfo);
        data.InfoTitle = Truncate(title, 63);
        data.Info = Truncate(body, 255);
        Shell_NotifyIcon(NimModify, ref data);
    }

    private void Add()
    {
        NotifyIconData data = CreateData(NifMessage | NifIcon | NifTip | NifShowTip);
        if (Shell_NotifyIcon(NimAdd, ref data))
        {
            data.Version = NotifyIconVersion4;
            Shell_NotifyIcon(NimSetVersion, ref data);
        }
    }

    private NotifyIconData CreateData(uint flags) => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(),
        Window = _window,
        Id = IconId,
        Flags = flags,
        CallbackMessage = CallbackMessage,
        Icon = _icon,
        Tip = Truncate(_tooltip, 127),
        Info = string.Empty,
        InfoTitle = string.Empty
    };

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];

    private void LoadCurrentIcon()
    {
        int size = TrayIconSize();
        // "light" icons are drawn for a light taskbar.
        string theme = IsTaskbarLight() ? "light" : "dark";
        string name = $"tray-{_state.ToString().ToLowerInvariant()}-{theme}.ico";
        string key = $"{name}@{size}";
        if (key == _iconKey)
        {
            return;
        }

        string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Tray", name);
        nint icon = LoadImage(0, path, ImageIcon, size, size, LrLoadFromFile);
        if (icon == 0)
        {
            Debug.WriteLine($"Tray icon not loaded: {path}");
            return;
        }

        nint previous = _icon;
        _icon = icon;
        _iconKey = key;
        if (previous != 0)
        {
            DestroyIcon(previous);
        }
    }

    private static int TrayIconSize()
    {
        nint taskbar = FindWindow("Shell_TrayWnd", null);
        uint dpi = taskbar != 0 ? GetDpiForWindow(taskbar) : 96;
        int wanted = (int)(16 * (dpi == 0 ? 96 : dpi) / 96);
        return wanted <= 16 ? 16 : wanted <= 20 ? 20 : wanted <= 24 ? 24 : 32;
    }

    private static bool IsTaskbarLight()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int value && value != 0;
        }
        catch (Exception ex) when (ex is IOException or System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private nint WindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        try
        {
            if (message == CallbackMessage)
            {
                uint notification = (uint)(lParam.ToInt64() & 0xFFFF);
                if (notification is NinSelect or NinKeySelect or NinBalloonUserClick)
                {
                    Activated?.Invoke(this, EventArgs.Empty);
                }
                else if (notification == WmContextMenu)
                {
                    long position = wParam.ToInt64();
                    ShowMenu((short)(position & 0xFFFF), (short)((position >> 16) & 0xFFFF));
                }

                return 0;
            }

            if (message == _taskbarCreated)
            {
                Add();
            }
            else if (message is WmSettingChange or WmDisplayChange)
            {
                Update(_state, _tooltip);
            }
            else if (message == WmClose)
            {
                CloseRequested?.Invoke(this, EventArgs.Empty);
                return 0;
            }
        }
        catch (Exception ex)
        {
            // An exception must not cross back into native code.
            Debug.WriteLine($"Tray message {message} failed: {ex}");
        }

        return DefWindowProc(window, message, wParam, lParam);
    }

    private void ShowMenu(int x, int y)
    {
        IReadOnlyList<TrayMenuItem>? items = MenuProvider?.Invoke();
        if (items is null)
        {
            return;
        }

        List<Action?> actions = [];
        nint menu = BuildMenu(items, actions);
        try
        {
            // Needed so the menu closes when the user clicks elsewhere.
            SetForegroundWindow(_window);
            int command = TrackPopupMenuEx(menu, TpmReturnCmd | TpmRightButton, x, y, _window, 0);
            PostMessage(_window, WmNull, 0, 0);
            if (command > 0 && command <= actions.Count)
            {
                actions[command - 1]?.Invoke();
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static nint BuildMenu(IReadOnlyList<TrayMenuItem> items, List<Action?> actions)
    {
        nint menu = CreatePopupMenu();
        foreach (TrayMenuItem item in items)
        {
            if (ReferenceEquals(item, TrayMenuItem.Separator))
            {
                AppendMenu(menu, MfSeparator, 0, null);
                continue;
            }

            uint flags = MfString;
            if (!item.Enabled)
            {
                flags |= MfGrayed;
            }

            if (item.Checked)
            {
                flags |= MfChecked;
            }

            string text = item.Text.Replace("&", "&&");
            if (item.Children is { } children)
            {
                AppendMenu(menu, flags | MfPopup, (nuint)BuildMenu(children, actions), text);
            }
            else
            {
                actions.Add(item.Invoke);
                AppendMenu(menu, flags, (nuint)actions.Count, text);
            }
        }

        return menu;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        NotifyIconData data = CreateData(0);
        Shell_NotifyIcon(NimDelete, ref data);
        if (_window != 0)
        {
            DestroyWindow(_window);
            _window = 0;
        }

        UnregisterClass(_className, GetModuleHandle(null));
        if (_icon != 0)
        {
            DestroyIcon(_icon);
            _icon = 0;
        }
    }

    private delegate nint WndProcDelegate(nint window, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size;
        public uint Style;
        public nint WndProc;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public string? MenuName;
        public string ClassName;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public nint Icon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Tip;

        public uint State;
        public uint StateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Info;

        public uint Version;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string InfoTitle;

        public uint InfoFlags;
        public Guid Item;
        public nint BalloonIcon;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? moduleName);

    [DllImport("user32.dll", EntryPoint = "RegisterClassExW", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WndClassEx wc);

    [DllImport("user32.dll", EntryPoint = "UnregisterClassW", CharSet = CharSet.Unicode)]
    private static extern bool UnregisterClass(string className, nint instance);

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(
        uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern nint DefWindowProc(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? windowName);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll", EntryPoint = "LoadImageW", CharSet = CharSet.Unicode)]
    private static extern nint LoadImage(nint instance, string name, uint type, int width, int height, uint load);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(nint menu, uint flags, nuint id, string? text);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint menu);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
}
