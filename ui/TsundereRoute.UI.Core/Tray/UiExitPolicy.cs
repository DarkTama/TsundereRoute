namespace TsundereRoute.UI.Core.Tray;

/// <summary>
/// The UI process only lives while it has a window: it ends when the main window and
/// the widget are both closed (the tray process keeps the app available).
/// </summary>
public static class UiExitPolicy
{
    public static bool ShouldExit(bool mainWindowOpen, bool widgetOpen, bool alreadyShuttingDown) =>
        !alreadyShuttingDown && !mainWindowOpen && !widgetOpen;
}

/// <summary>What the tray does right after it starts.</summary>
public static class TrayStartupPlan
{
    /// <summary>
    /// Start the UI in widget-restore mode only when the widget was open last session
    /// and the UI did not start this tray itself (it restores its own widget).
    /// </summary>
    public static bool ShouldRestoreWidget(bool startedByUi, bool widgetWasOpen) =>
        widgetWasOpen && !startedByUi;
}
