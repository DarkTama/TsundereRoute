using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Tray;

public enum TrayCommandKind
{
    /// <summary>Nothing to do (a plain start or "--tray").</summary>
    None,
    /// <summary>Open the main window, optionally on a page.</summary>
    Open,
    ToggleWidget,
    /// <summary>Close the UI and then the tray itself.</summary>
    Quit,
    /// <summary>Re-read language, notification and update preferences changed in the UI.</summary>
    Refresh,
    /// <summary>Open the About page and start the update download.</summary>
    UpdateNow,
    /// <summary>Menu only: set the link mode (the argument is the mode).</summary>
    SetMode
}

/// <summary>What the tray was asked to do, from its command line or its menu.</summary>
public sealed record TrayCommand(TrayCommandKind Kind, string? Argument = null)
{
    public static TrayCommand None { get; } = new(TrayCommandKind.None);
    public static TrayCommand OpenMain { get; } = new(TrayCommandKind.Open);
    public static TrayCommand Widget { get; } = new(TrayCommandKind.ToggleWidget);
    public static TrayCommand QuitAll { get; } = new(TrayCommandKind.Quit);
    public static TrayCommand RefreshSettings { get; } = new(TrayCommandKind.Refresh);
    public static TrayCommand InstallUpdate { get; } = new(TrayCommandKind.UpdateNow);

    public static TrayCommand OpenPage(string? page) => new(TrayCommandKind.Open, CommandLineOptions.NormalizePage(page));

    public static TrayCommand Mode(string mode) => new(TrayCommandKind.SetMode, mode);

    /// <summary>The UI command line that carries this command out; null when the UI is not involved.</summary>
    public string? ToUiArguments() => Kind switch
    {
        TrayCommandKind.Open => Argument is null ? "--show" : $"--page {Argument}",
        TrayCommandKind.ToggleWidget => "--widget",
        TrayCommandKind.Quit => "--quit",
        TrayCommandKind.UpdateNow => "--install-update",
        _ => null
    };

    /// <summary>
    /// Parses the tray's own command line. The last command word wins, like the UI's parser.
    /// "--from-ui" is a flag, not a command.
    /// </summary>
    public static TrayCommand Parse(IReadOnlyList<string> args, out bool startedByUi)
    {
        TrayCommand command = None;
        startedByUi = false;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i].Trim();
            if (arg.Equals("--from-ui", StringComparison.OrdinalIgnoreCase))
            {
                startedByUi = true;
            }
            else if (arg.Equals("--tray", StringComparison.OrdinalIgnoreCase))
            {
                command = None;
            }
            else if (arg.Equals("--show", StringComparison.OrdinalIgnoreCase))
            {
                command = OpenMain;
            }
            else if (arg.Equals("--widget", StringComparison.OrdinalIgnoreCase))
            {
                command = Widget;
            }
            else if (arg.Equals("--quit", StringComparison.OrdinalIgnoreCase))
            {
                command = QuitAll;
            }
            else if (arg.Equals("--refresh", StringComparison.OrdinalIgnoreCase))
            {
                command = RefreshSettings;
            }
            else if (arg.Equals("--install-update", StringComparison.OrdinalIgnoreCase))
            {
                command = InstallUpdate;
            }
            else if (arg.Equals("--page", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                command = OpenPage(args[++i]);
            }
            else if (arg.StartsWith("--page=", StringComparison.OrdinalIgnoreCase))
            {
                command = OpenPage(arg["--page=".Length..]);
            }
        }

        return command;
    }

    public static TrayCommand Parse(IReadOnlyList<string> args) => Parse(args, out _);
}
