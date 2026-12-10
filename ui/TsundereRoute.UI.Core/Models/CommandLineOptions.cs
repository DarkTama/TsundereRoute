using System.Text;

namespace TsundereRoute.UI.Core.Models;

public enum LaunchAction
{
    ShowMainWindow,
    ToggleWidget
}

public sealed record CommandLineOptions(LaunchAction Action, string? Page = null)
{
    public static CommandLineOptions Parse(IReadOnlyList<string> args)
    {
        LaunchAction action = LaunchAction.ShowMainWindow;
        string? page = null;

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

        return new CommandLineOptions(action, page);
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
