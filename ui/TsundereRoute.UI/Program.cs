using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using Windows.ApplicationModel.Activation;

namespace TsundereRoute.UI;

public static class Program
{
    private const string InstanceKey = "TsundereRoute.UI";

    [STAThread]
    public static int Main(string[] args)
    {
        // Used by the installer: change the sign-in entry and exit, no window.
        if (CommandLineOptions.ParseAutostartCommand(args) is { } autostart)
        {
            return ApplyAutostart(autostart);
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();

        if (DecideRedirection())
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

    private static int ApplyAutostart(string command)
    {
        try
        {
            StartupRegistration startup = StartupRegistration.ForCurrentProcess();
            switch (command)
            {
                case "on":
                    startup.Enable();
                    break;
                case "off":
                    startup.Disable();
                    break;
                default:
                    startup.Register();
                    break;
            }

            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return 1;
        }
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
        if (e.Kind == ExtendedActivationKind.AppNotification && e.Data is AppNotificationActivatedEventArgs toast)
        {
            App.CurrentApp?.HandleRedirectedNotification(toast);
            return;
        }

        string? rawArguments = null;
        if (e.Kind == ExtendedActivationKind.Launch && e.Data is ILaunchActivatedEventArgs launchArgs)
        {
            rawArguments = launchArgs.Arguments;
        }

        App.CurrentApp?.HandleRedirectedActivation(rawArguments);
    }
}
