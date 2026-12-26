using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using TsundereRoute.UI.Core.Tray;

namespace TsundereRoute.UI.Services;

/// <summary>The UI's side of the tray process: start it when missing, tell it about changes.</summary>
public static class TrayLink
{
    /// <summary>True while the tray process runs (its per-session mutex exists).</summary>
    public static bool IsRunning()
    {
        if (!Mutex.TryOpenExisting(TrayProcessInfo.MutexName, out Mutex? mutex))
        {
            return false;
        }

        mutex.Dispose();
        return true;
    }

    /// <summary>
    /// Starts the tray when it is not running, so the icon, toasts and autostart are always
    /// served. "--from-ui" keeps it from also restoring the widget this process handles itself.
    /// </summary>
    public static void EnsureRunning()
    {
        _ = Task.Run(() =>
        {
            if (IsRunning())
            {
                return;
            }

            string path = TrayProcessInfo.TrayExeFromUiDirectory(AppContext.BaseDirectory);
            try
            {
                using Process? process = Process.Start(new ProcessStartInfo(path, "--tray --from-ui")
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(path) ?? AppContext.BaseDirectory
                });
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
            {
                Debug.WriteLine($"Tray could not be started: {ex.Message}");
            }
        });
    }

    /// <summary>Tells a running tray to re-read language, notification and update settings.</summary>
    public static void NotifySettingsChanged() => Send("--refresh");

    private static void Send(string commandLine)
    {
        nint window = FindWindow(TrayProcessInfo.WindowClassName, null);
        if (window == 0)
        {
            return;
        }

        IntPtr text = Marshal.StringToHGlobalUni(commandLine);
        IntPtr block = Marshal.AllocHGlobal(Marshal.SizeOf<CopyData>());
        try
        {
            Marshal.StructureToPtr(
                new CopyData
                {
                    Data = (nuint)TrayProcessInfo.CommandMessageId,
                    Size = (uint)((commandLine.Length + 1) * sizeof(char)),
                    Pointer = text
                },
                block,
                fDeleteOld: false);
            SendMessageTimeout(window, WmCopyData, 0, block, SmtoAbortIfHung, 2000, out _);
        }
        finally
        {
            Marshal.FreeHGlobal(block);
            Marshal.FreeHGlobal(text);
        }
    }

    private const uint WmCopyData = 0x004A;
    private const uint SmtoAbortIfHung = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct CopyData
    {
        public nuint Data;
        public uint Size;
        public nint Pointer;
    }

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string? className, string? windowName);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(
        nint window, uint message, nint wParam, nint lParam, uint flags, uint timeoutMs, out nint result);
}
