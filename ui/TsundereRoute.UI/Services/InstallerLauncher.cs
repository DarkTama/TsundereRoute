using System.ComponentModel;
using System.Diagnostics;

namespace TsundereRoute.UI.Services;

/// <summary>Runs a verified installer silently; Windows asks for elevation.</summary>
public static class InstallerLauncher
{
    private const string SilentArguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART";
    private const int ErrorCancelled = 1223;

    public static bool Launch(string path)
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(path, SilentArguments) { UseShellExecute = true });
            return process is not null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return false;
        }
    }
}
