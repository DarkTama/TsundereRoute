using System.ComponentModel;
using System.Diagnostics;
using TsundereRoute.UI.Core.Tray;

namespace TsundereRoute.Tray;

/// <summary>Starts the WinUI process; a running UI takes the command through its own single-instance redirect.</summary>
internal static class UiLauncher
{
    private static string UiPath => TrayProcessInfo.UiExeFromTrayDirectory(AppContext.BaseDirectory);

    public static bool Launch(string arguments)
    {
        string path = UiPath;
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(path, arguments)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(path) ?? AppContext.BaseDirectory
            });
            return process is not null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return false;
        }
    }

    public static bool IsUiRunning()
    {
        Process[] processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(TrayProcessInfo.UiExeName));
        foreach (Process process in processes)
        {
            process.Dispose();
        }

        return processes.Length > 0;
    }

    /// <summary>Waits until no UI process is left, or the timeout passes.</summary>
    public static void WaitForUiExit(TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (IsUiRunning() && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(150);
        }
    }
}
