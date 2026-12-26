namespace TsundereRoute.UI.Core.Tray;

/// <summary>Names and install layout shared by the UI and the tray process.</summary>
public static class TrayProcessInfo
{
    /// <summary>AppUserModelID of the tray process and of the Start Menu shortcut that brands its toasts.</summary>
    public const string AppUserModelId = "TsundereRoute.Tray";

    public const string TrayExeName = "TsundereRoute.Tray.exe";
    public const string UiExeName = "TsundereRoute.UI.exe";

    /// <summary>Per-session mutex: the tray is running while it exists.</summary>
    public const string MutexName = @"Local\TsundereRoute.Tray";

    /// <summary>Class of the tray's hidden window, which receives commands from other processes.</summary>
    public const string WindowClassName = "TsundereRoute.Tray.Window";

    /// <summary>dwData of the WM_COPYDATA that carries a command line.</summary>
    public const long CommandMessageId = 0x54525431; // "TRT1"

    // Installed side by side: {app}\ui\TsundereRoute.UI.exe and {app}\tray\TsundereRoute.Tray.exe.
    public static string TrayExeFromUiDirectory(string uiDirectory) =>
        Path.GetFullPath(Path.Combine(uiDirectory, "..", "tray", TrayExeName));

    public static string UiExeFromTrayDirectory(string trayDirectory) =>
        Path.GetFullPath(Path.Combine(trayDirectory, "..", "ui", UiExeName));
}
