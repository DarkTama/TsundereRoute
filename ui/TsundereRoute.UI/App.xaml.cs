using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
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
        // The process ends when the last window closes (WindowManager decides), not before.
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
    }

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
            case LaunchAction.Quit:
                Services.WindowManager.Quit();
                break;

            case LaunchAction.TrayOnly:
            case LaunchAction.RestoreWidget:
                // Bring the widget back if it was open last time; with nothing to show
                // the process ends (the tray keeps the app available).
                Services.WidgetHost.RestoreIfWasOpen();
                Services.WindowManager.EvaluateExit();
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

                if (options.InstallUpdate)
                {
                    // The tray's daily check saved the release; install it from the About page.
                    Services.Updates.RefreshFromSavedState();
                    _ = Services.Updates.DownloadAndInstallAsync();
                }

                break;
        }
    }
}
