using TsundereRoute.UI.Core.Localization;

namespace TsundereRoute.UI.Core.Updates;

/// <summary>The status line for the current update phase.</summary>
public static class UpdateText
{
    public static string Status(UpdateController updates, ILocalizer loc)
    {
        string version = updates.Available?.Version ?? string.Empty;
        return updates.Phase switch
        {
            UpdatePhase.Checking => loc["Update.Status.Checking"],
            UpdatePhase.UpToDate => loc["Update.Status.UpToDate"],
            UpdatePhase.Available => loc.Format("Update.Status.Available", version),
            UpdatePhase.Downloading => loc.Format("Update.Status.Downloading", version, (int)(updates.Progress * 100)),
            UpdatePhase.Installing => loc["Update.Status.Installing"],
            UpdatePhase.Failed => loc[$"Update.Error.{updates.Failure}"],
            UpdatePhase.DevelopmentBuild => loc["Update.Status.Development"],
            _ => loc["Update.Status.Idle"]
        };
    }
}
