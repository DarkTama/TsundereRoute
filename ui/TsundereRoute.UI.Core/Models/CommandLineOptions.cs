using System.Text;

namespace TsundereRoute.UI.Core.Models;

public enum LaunchAction
{
    ShowMainWindow,
    ToggleWidget,
    /// <summary>Start with no window: only brings the widget back if it was open (legacy sign-in entry).</summary>
    TrayOnly,
    /// <summary>Close the UI cleanly (the tray's Quit).</summary>
    Quit,
    /// <summary>Open the widget only if it was open last session, no main window.</summary>
    RestoreWidget
}

public sealed record CommandLineOptions(LaunchAction Action, string? Page = null, bool InstallUpdate = false)
{
    public static CommandLineOptions Parse(IReadOnlyList<string> args)
    {
        LaunchAction action = LaunchAction.ShowMainWindow;
        string? page = null;
        bool installUpdate = false;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i].Trim();
            if (string.IsNullOrEmpty(arg))
            {
                continue;
            }

            if (arg.Equals("--widget", StringComparison.OrdinalIgnoreCase))
            {
                action = LaunchAction.ToggleWidget;
                continue;
            }

            if (arg.Equals("--quit", StringComparison.OrdinalIgnoreCase))
            {
                action = LaunchAction.Quit;
                continue;
            }

            if (arg.Equals("--restore-widget", StringComparison.OrdinalIgnoreCase))
            {
                action = LaunchAction.RestoreWidget;
                continue;
            }

            // Opens the About page and starts the download-and-install flow there.
            if (arg.Equals("--install-update", StringComparison.OrdinalIgnoreCase))
            {
                action = LaunchAction.ShowMainWindow;
                page = "about";
                installUpdate = true;
                continue;
            }

            if (arg.Equals("--tray", StringComparison.OrdinalIgnoreCase))
            {
                action = LaunchAction.TrayOnly;
                continue;
            }

            // A click on a toast started the app; the click itself decides what to show.
            if (arg.StartsWith("----AppNotificationActivated", StringComparison.OrdinalIgnoreCase))
            {
                action = LaunchAction.TrayOnly;
                continue;
            }

            if (arg.Equals("--show", StringComparison.OrdinalIgnoreCase))
            {
                action = LaunchAction.ShowMainWindow;
                continue;
            }

            if (arg.Equals("--page", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                action = LaunchAction.ShowMainWindow;
                page = NormalizePage(args[++i]);
                continue;
            }

            if (arg.StartsWith("--page=", StringComparison.OrdinalIgnoreCase))
            {
                action = LaunchAction.ShowMainWindow;
                page = NormalizePage(arg["--page=".Length..]);
            }
        }

        return new CommandLineOptions(action, page, installUpdate);
    }

    public static CommandLineOptions ParseArgumentString(string? argumentString)
    {
        if (string.IsNullOrWhiteSpace(argumentString))
        {
            return new CommandLineOptions(LaunchAction.ShowMainWindow);
        }

        List<string> tokens = SplitCommandLine(argumentString);
        if (tokens.Count > 0 && !tokens[0].StartsWith('-'))
        {
            // Activation arguments in unpackaged WinUI apps can begin with the executable path.
            if (tokens[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                tokens[0].EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                tokens.RemoveAt(0);
            }
        }

        return Parse(tokens);
    }

    /// <summary>
    /// The value of "--autostart on|off|register", which changes the sign-in
    /// entry and exits without opening the app. Null when absent or unknown.
    /// </summary>
    public static string? ParseAutostartCommand(IReadOnlyList<string> args)
    {
        for (int i = 0; i + 1 < args.Count; i++)
        {
            if (args[i].Equals("--autostart", StringComparison.OrdinalIgnoreCase))
            {
                string value = args[i + 1].Trim().ToLowerInvariant();
                return value is "on" or "off" or "register" ? value : null;
            }
        }

        return null;
    }

    public static string? NormalizePage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "dashboard" => "dashboard",
            "pingtracer" or "ping-tracer" or "pingmon" => "pingtracer",
            "traceroute" or "trace" or "mtr" => "traceroute",
            "settings" => "settings",
            "about" => "about",
            _ => null
        };
    }

    private static List<string> SplitCommandLine(string input)
    {
        List<string> results = [];
        StringBuilder current = new();
        bool inQuotes = false;

        foreach (char c in input)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    results.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            results.Add(current.ToString());
        }

        return results;
    }
}
