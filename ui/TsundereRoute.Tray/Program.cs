using System.Runtime.InteropServices;
using TsundereRoute.Tray.Native;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Tray;

namespace TsundereRoute.Tray;

internal static class Program
{
    // Held for the whole process: the tray is "running" while this mutex exists.
    private static Mutex? s_instanceMutex;

    private static int Main(string[] args)
    {
        // Used by the installer and the UI's Settings: change the sign-in entry and exit.
        if (CommandLineOptions.ParseAutostartCommand(args) is { } autostart)
        {
            return ApplyAutostart(autostart);
        }

        // Toasts are attributed to this ID, which the installer's Start Menu shortcut also carries.
        NativeMethods.SetCurrentProcessExplicitAppUserModelID(TrayProcessInfo.AppUserModelId);

        TrayCommand command = TrayCommand.Parse(args, out bool startedByUi);

        s_instanceMutex = new Mutex(true, TrayProcessInfo.MutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            return Forward(command, args);
        }

        // "--quit" with no tray running: the installer asks politely before it stops processes.
        if (command.Kind == TrayCommandKind.Quit)
        {
            return 0;
        }

        using TrayApp app = new(startedByUi, command);
        return app.Run();
    }

    private static int ApplyAutostart(string command)
    {
        try
        {
            StartupRegistration startup = StartupRegistration.ForCurrentProcess();
            switch (command)
            {
                case "on":
                    startup.Enable();
                    break;
                case "off":
                    startup.Disable();
                    break;
                default:
                    startup.Register();
                    break;
            }

            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return 1;
        }
    }

    /// <summary>Hands the command to the running tray's window (WM_COPYDATA) and ends.</summary>
    private static unsafe int Forward(TrayCommand command, string[] args)
    {
        if (command.Kind == TrayCommandKind.None)
        {
            return 0;
        }

        string text = string.Join('\n', args);
        for (int attempt = 0; attempt < 30; attempt++)
        {
            nint window = NativeMethods.FindWindow(TrayProcessInfo.WindowClassName, null);
            if (window != 0)
            {
                fixed (char* chars = text)
                {
                    CopyDataStruct data = new()
                    {
                        Data = (nuint)TrayProcessInfo.CommandMessageId,
                        Size = (uint)((text.Length + 1) * sizeof(char)),
                        Pointer = (nint)chars
                    };
                    NativeMethods.SendMessageTimeout(
                        window, NativeMethods.WmCopyData, 0, (nint)(&data), NativeMethods.SmtoAbortIfHung, 3000, out _);
                }

                return 0;
            }

            // The first instance may still be creating its window.
            Thread.Sleep(100);
        }

        return 1;
    }
}
