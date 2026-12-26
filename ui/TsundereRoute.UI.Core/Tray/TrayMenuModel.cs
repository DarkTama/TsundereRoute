using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Tray;

/// <summary>One entry of the tray context menu; a click carries out <see cref="Command"/>.</summary>
public sealed record TrayMenuItem(
    string Text,
    TrayCommand? Command = null,
    bool Enabled = true,
    bool Checked = false,
    IReadOnlyList<TrayMenuItem>? Children = null)
{
    public static TrayMenuItem Separator { get; } = new(string.Empty);

    public bool IsSeparator => ReferenceEquals(this, Separator);
}

public static class TrayMenuBuilder
{
    /// <param name="presentation">The status line shown (disabled) at the top.</param>
    /// <param name="availableUpdateVersion">A newer release the daily check found, or null.</param>
    public static IReadOnlyList<TrayMenuItem> Build(
        ILocalizer loc,
        SummarySnapshot? summary,
        bool connected,
        TrayPresentation presentation,
        string? availableUpdateVersion = null)
    {
        string? mode = connected ? summary?.Mode : null;

        TrayMenuItem ModeItem(string text, string value) =>
            new(text, TrayCommand.Mode(value), connected, mode == value);

        TrayMenuItem[] modes =
        [
            ModeItem(loc["Tray.Mode.Auto"], LinkMode.Auto),
            ModeItem(loc.Format("Tray.Mode.Primary", summary?.PrimaryName ?? string.Empty), LinkMode.ForcePrimary),
            ModeItem(loc.Format("Tray.Mode.Secondary", summary?.SecondaryName ?? string.Empty), LinkMode.ForceSecondary)
        ];

        List<TrayMenuItem> items =
        [
            new(presentation.Status, Enabled: false),
            TrayMenuItem.Separator,
            new(loc["Tray.Open"], TrayCommand.OpenMain),
            new(loc["Tray.Widget"], TrayCommand.Widget)
        ];

        if (!string.IsNullOrWhiteSpace(availableUpdateVersion))
        {
            items.Add(new TrayMenuItem(loc.Format("TrayApp.UpdateTo", availableUpdateVersion), TrayCommand.InstallUpdate));
        }

        items.Add(TrayMenuItem.Separator);

        // Without a primary adapter there is nothing to switch between.
        if (summary?.WifiOnly != true)
        {
            items.Add(new TrayMenuItem(loc["Tray.Mode"], Children: modes));
            items.Add(TrayMenuItem.Separator);
        }

        items.Add(new TrayMenuItem(loc["Tray.Quit"], TrayCommand.QuitAll));
        return items;
    }
}
