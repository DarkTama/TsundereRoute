using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using TsundereRoute.Tray.Native;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Tray;
using static TsundereRoute.Tray.Native.NativeMethods;

namespace TsundereRoute.Tray;

/// <summary>
/// The tray's only window: hidden, owns the notification-area icon, the context menu,
/// the timers and the queue that moves work onto the message-loop thread.
/// </summary>
internal sealed unsafe class TrayWindow : IUiDispatcher, IDisposable
{
    private const uint IconId = 1;
    private const uint CallbackMessage = WmApp + 1;
    private const uint RunMessage = WmApp + 2;

    // The window procedure is a static native callback; there is exactly one window.
    private static TrayWindow? s_current;

    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly uint _taskbarCreated;
    private nint _window;
    private nint _icon;
    private string _iconKey = string.Empty;
    private string _tooltip = "TsundereRoute";
    private TrayIconState _state = TrayIconState.Idle;
    private bool _disposed;

    public TrayWindow()
    {
        s_current = this;
        nint module = GetModuleHandle(null);

        fixed (char* className = TrayProcessInfo.WindowClassName)
        {
            WndClassEx wc = new()
            {
                Size = (uint)sizeof(WndClassEx),
                WndProc = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint>)&WindowProc,
                Instance = module,
                ClassName = className
            };
            RegisterClassEx(in wc);
        }

        // A hidden top-level window (not message-only) so it receives broadcasts such as TaskbarCreated.
        _window = CreateWindowEx(0, TrayProcessInfo.WindowClassName, "TsundereRoute", 0, 0, 0, 0, 0, 0, 0, module, 0);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        LoadCurrentIcon();
        Add();
    }

    public nint Handle => _window;

    /// <summary>Left click or keyboard activation of the icon.</summary>
    public event Action? Activated;

    /// <summary>The user clicked a balloon.</summary>
    public event Action? BalloonClicked;

    /// <summary>Something asked the tray to close (installer, task manager).</summary>
    public event Action? CloseRequested;

    /// <summary>A command line sent by a second launch of the tray exe.</summary>
    public event Action<string[]>? CommandLineReceived;

    public event Action<nuint>? TimerTick;

    /// <summary>Builds the menu each time it opens.</summary>
    public Func<IReadOnlyList<TrayMenuItem>>? MenuProvider { get; set; }

    public event Action<TrayCommand>? MenuCommand;

    /// <summary>Runs on the message-loop thread; never inline, so ordering is kept.</summary>
    public bool TryEnqueue(Action action)
    {
        if (_disposed || _window == 0)
        {
            return false;
        }

        _queue.Enqueue(action);
        PostMessage(_window, RunMessage, 0, 0);
        return true;
    }

    public int Run()
    {
        while (GetMessage(out Msg message, 0, 0, 0) > 0)
        {
            TranslateMessage(in message);
            DispatchMessage(in message);
        }

        return 0;
    }

    public void Exit() => PostQuitMessage(0);

    public void StartTimer(nuint id, TimeSpan interval) => SetTimer(_window, id, (uint)interval.TotalMilliseconds, 0);

    public void StopTimer(nuint id) => KillTimer(_window, id);

    public void UpdateIcon(TrayIconState state, string tooltip)
    {
        if (_disposed)
        {
            return;
        }

        _state = state;
        _tooltip = tooltip;
        LoadCurrentIcon();
        NotifyIconData data = CreateData(NifIcon | NifTip | NifShowTip);
        if (!ShellNotifyIcon(NimModify, ref data))
        {
            // The taskbar was not ready when the icon was first added.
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
        data.SetInfoTitle(BalloonText.Truncate(title, BalloonText.MaxTitleLength));
        data.SetInfo(BalloonText.Truncate(body, BalloonText.MaxBodyLength));
        ShellNotifyIcon(NimModify, ref data);
    }

    private void Add()
    {
        NotifyIconData data = CreateData(NifMessage | NifIcon | NifTip | NifShowTip);
        if (ShellNotifyIcon(NimAdd, ref data))
        {
            data.Version = NotifyIconVersion4;
            ShellNotifyIcon(NimSetVersion, ref data);
        }
    }

    private NotifyIconData CreateData(uint flags)
    {
        NotifyIconData data = default;
        data.Size = (uint)sizeof(NotifyIconData);
        data.Window = _window;
        data.Id = IconId;
        data.Flags = flags;
        data.CallbackMessage = CallbackMessage;
        data.Icon = _icon;
        data.SetTip(BalloonText.Truncate(_tooltip, TrayPresentation.MaxTooltipLength + 1));
        return data;
    }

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

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WindowProc(nint window, uint message, nint wParam, nint lParam)
    {
        TrayWindow? self = s_current;
        if (self is null)
        {
            return DefWindowProc(window, message, wParam, lParam);
        }

        try
        {
            if (self.Dispatch(window, message, wParam, lParam, out nint result))
            {
                return result;
            }
        }
        catch (Exception)
        {
            // An exception must not cross back into native code.
        }

        return DefWindowProc(window, message, wParam, lParam);
    }

    private bool Dispatch(nint window, uint message, nint wParam, nint lParam, out nint result)
    {
        result = 0;

        if (message == CallbackMessage)
        {
            uint notification = (uint)(lParam.ToInt64() & 0xFFFF);
            if (notification is NinSelect or NinKeySelect)
            {
                Activated?.Invoke();
            }
            else if (notification == NinBalloonUserClick)
            {
                BalloonClicked?.Invoke();
            }
            else if (notification == WmContextMenu)
            {
                long position = wParam.ToInt64();
                ShowMenu((short)(position & 0xFFFF), (short)((position >> 16) & 0xFFFF));
            }

            return true;
        }

        if (message == RunMessage)
        {
            while (_queue.TryDequeue(out Action? action))
            {
                try
                {
                    action();
                }
                catch (Exception)
                {
                    // One failed callback must not stop the rest.
                }
            }

            return true;
        }

        if (message == _taskbarCreated)
        {
            Add();
            return true;
        }

        switch (message)
        {
            case WmSettingChange or WmDisplayChange:
                UpdateIcon(_state, _tooltip);
                return true;
            case WmTimer:
                TimerTick?.Invoke((nuint)wParam);
                return true;
            case WmCopyData:
                result = ReceiveCommandLine(lParam) ? 1 : 0;
                return true;
            case WmClose or WmEndSession:
                CloseRequested?.Invoke();
                return true;
            default:
                return false;
        }
    }

    private bool ReceiveCommandLine(nint lParam)
    {
        CopyDataStruct* data = (CopyDataStruct*)lParam;
        if (data is null || data->Data != (nuint)TrayProcessInfo.CommandMessageId || data->Pointer == 0)
        {
            return false;
        }

        string text = new((char*)data->Pointer, 0, (int)(data->Size / sizeof(char)));
        string[] args = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        CommandLineReceived?.Invoke(args);
        return true;
    }

    private void ShowMenu(int x, int y)
    {
        IReadOnlyList<TrayMenuItem>? items = MenuProvider?.Invoke();
        if (items is null)
        {
            return;
        }

        List<TrayCommand?> commands = [];
        nint menu = BuildMenu(items, commands);
        try
        {
            // Needed so the menu closes when the user clicks elsewhere.
            SetForegroundWindow(_window);
            int selected = TrackPopupMenuEx(menu, TpmReturnCmd | TpmRightButton, x, y, _window, 0);
            PostMessage(_window, WmNull, 0, 0);
            if (selected > 0 && selected <= commands.Count && commands[selected - 1] is { } command)
            {
                MenuCommand?.Invoke(command);
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static nint BuildMenu(IReadOnlyList<TrayMenuItem> items, List<TrayCommand?> commands)
    {
        nint menu = CreatePopupMenu();
        foreach (TrayMenuItem item in items)
        {
            if (item.IsSeparator)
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

            string text = item.Text.Replace("&", "&&", StringComparison.Ordinal);
            if (item.Children is { } children)
            {
                AppendMenu(menu, flags | MfPopup, (nuint)BuildMenu(children, commands), text);
            }
            else
            {
                commands.Add(item.Command);
                AppendMenu(menu, flags, (nuint)commands.Count, text);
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
        ShellNotifyIcon(NimDelete, ref data);
        if (_window != 0)
        {
            DestroyWindow(_window);
            _window = 0;
        }

        UnregisterClass(TrayProcessInfo.WindowClassName, GetModuleHandle(null));
        if (_icon != 0)
        {
            DestroyIcon(_icon);
            _icon = 0;
        }
    }
}
