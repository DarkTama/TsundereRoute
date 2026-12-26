using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using TsundereRoute.UI.Core.Models;
using Windows.ApplicationModel.Activation;

namespace TsundereRoute.UI;

public static class Program
{
    private const string InstanceKey = "TsundereRoute.UI";

    [STAThread]
    public static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        if (DecideRedirection())
        {
            return 0;
        }

        // "--quit" with no UI running: nothing to close, and no reason to start up.
        if (CommandLineOptions.Parse(args).Action == LaunchAction.Quit)
        {
            return 0;
        }

        Application.Start(p =>
        {
            DispatcherQueueSynchronizationContext context = new(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });

        return 0;
    }

    private static bool DecideRedirection()
    {
        AppActivationArguments activatedArgs = AppInstance.GetCurrent().GetActivatedEventArgs();
        AppInstance mainInstance = AppInstance.FindOrRegisterForKey(InstanceKey);

        if (!mainInstance.IsCurrent)
        {
            RedirectActivationTo(activatedArgs, mainInstance);
            return true;
        }

        mainInstance.Activated += OnMainInstanceActivated;
        return false;
    }

    private static void RedirectActivationTo(AppActivationArguments args, AppInstance targetInstance)
    {
        using ManualResetEventSlim redirectCompleted = new(false);

        Task.Run(async () =>
        {
            try
            {
                await targetInstance.RedirectActivationToAsync(args);
            }
            finally
            {
                redirectCompleted.Set();
            }
        });

        redirectCompleted.Wait(TimeSpan.FromSeconds(5));
    }

    private static void OnMainInstanceActivated(object? sender, AppActivationArguments e)
    {
        string? rawArguments = null;
        if (e.Kind == ExtendedActivationKind.Launch && e.Data is ILaunchActivatedEventArgs launchArgs)
        {
            rawArguments = launchArgs.Arguments;
        }

        App.CurrentApp?.HandleRedirectedActivation(rawArguments);
    }
}
