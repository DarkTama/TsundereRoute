using TsundereRoute.UI.Core.Tray;

namespace TsundereRoute.UI.Core.Services;

public enum StartupMigrationResult
{
    /// <summary>No sign-in entry exists; nothing to do.</summary>
    NotRegistered,
    AlreadyCurrent,
    /// <summary>The entry points at something else (not one of our executables); left alone.</summary>
    Unrelated,
    Rewritten
}

/// <summary>
/// Earlier releases signed in with "TsundereRoute.UI.exe --tray". The sign-in entry now
/// starts the tray process; only the Run value is rewritten, so the Task Manager
/// enabled/disabled choice (StartupApproved) is untouched.
/// </summary>
public static class StartupMigration
{
    public static StartupMigrationResult MigrateToTray(IRunKeyStore store, string trayExePath)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(trayExePath);

        string? current = store.GetRunValue(StartupRegistration.ValueName);
        if (string.IsNullOrWhiteSpace(current))
        {
            return StartupMigrationResult.NotRegistered;
        }

        string fileName = Path.GetFileName(ExecutableOf(current));
        if (!fileName.Equals(TrayProcessInfo.UiExeName, StringComparison.OrdinalIgnoreCase) &&
            !fileName.Equals(TrayProcessInfo.TrayExeName, StringComparison.OrdinalIgnoreCase))
        {
            return StartupMigrationResult.Unrelated;
        }

        string expected = StartupRegistration.CommandFor(trayExePath);
        if (string.Equals(current.Trim(), expected, StringComparison.OrdinalIgnoreCase))
        {
            return StartupMigrationResult.AlreadyCurrent;
        }

        store.SetRunValue(StartupRegistration.ValueName, expected);
        return StartupMigrationResult.Rewritten;
    }

    /// <summary>The executable inside a Run command ("path" args, or path args).</summary>
    public static string ExecutableOf(string command)
    {
        string trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            int end = trimmed.IndexOf('"', 1);
            return end > 0 ? trimmed[1..end] : trimmed[1..];
        }

        int space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }
}
