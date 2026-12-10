using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Services;

namespace TsundereRoute.UI;

public partial class App : Application
{
    public static App? CurrentApp => Current as App;

    public AppServices Services { get; private set; } = null!;

    public App()
    {
        InitializeComponent();
        // The app stays in the tray with no window open; only Quit ends it.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        DispatcherQueue dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        Services = new AppServices(dispatcherQueue);
        Services.StartShell();
        Services.SummaryStore.Start();

        string[] cliArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();
        CommandLineOptions options = cliArgs.Length > 0
            ? CommandLineOptions.Parse(cliArgs)
            : CommandLineOptions.ParseArgumentString(args.Arguments);

        ApplyCommandLineOptions(options, isInitialLaunch: true);

        AppActivationArguments activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        if (activation.Kind == ExtendedActivationKind.AppNotification &&
            activation.Data is AppNotificationActivatedEventArgs toast)
        {
            Services.Notifications.Handle(toast);
        }
    }

    public void HandleRedirectedNotification(AppNotificationActivatedEventArgs args) =>
        Services?.Notifications.Handle(args);

    public void HandleRedirectedActivation(string? rawArguments)
    {
        if (Services is null)
        {
            return;
        }

        CommandLineOptions options = CommandLineOptions.ParseArgumentString(rawArguments);
        Services.UiDispatcher.TryEnqueue(() => ApplyCommandLineOptions(options, isInitialLaunch: false));
    }

    private void ApplyCommandLineOptions(CommandLineOptions options, bool isInitialLaunch)
    {
        switch (options.Action)
        {
            case LaunchAction.TrayOnly:
                // Sign-in autostart and post-install relaunch use "--tray": bring the widget back if it
                // was open last time. A second "--tray" launch has nothing to do.
                if (isInitialLaunch)
                {
                    Services.WidgetHost.RestoreIfWasOpen();
                }

                break;

            case LaunchAction.ToggleWidget:
                Services.WindowManager.ToggleWidget();
                if (isInitialLaunch && !Services.WidgetHost.IsOpen)
                {
                    Services.WindowManager.ShowMainWindow();
                }

                break;

            case LaunchAction.ShowMainWindow:
            default:
                Services.WindowManager.ShowMainWindow(options.Page);
                if (isInitialLaunch)
                {
                    Services.WidgetHost.RestoreIfWasOpen();
                }

                break;
        }
    }
}
