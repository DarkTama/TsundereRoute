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
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        DispatcherQueue dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        Services = new AppServices(dispatcherQueue);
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
