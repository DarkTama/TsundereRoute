using Microsoft.Win32;

namespace TsundereRoute.UI.Core.Services;

/// <summary>The current user's Run key and Task Manager's matching approval value.</summary>
public interface IRunKeyStore
{
    string? GetRunValue(string name);
    void SetRunValue(string name, string command);
    void DeleteRunValue(string name);
    byte[]? GetApprovedValue(string name);
    void DeleteApprovedValue(string name);
}

/// <summary>
/// "Start TsundereRoute when I sign in": a per-user Run entry, which Task Manager
/// lists under Startup apps and can disable on its own.
/// </summary>
public sealed class StartupRegistration
{
    public const string ValueName = "TsundereRoute";

    private readonly IRunKeyStore _store;

    public StartupRegistration(IRunKeyStore store, string executablePath)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        Command = CommandFor(executablePath);
    }

    /// <summary>The Run value for a tray executable.</summary>
    public static string CommandFor(string executablePath) => $"\"{executablePath}\" --tray";

    public static StartupRegistration ForTray(string trayExePath) => new(new RegistryRunKeyStore(), trayExePath);

    public static StartupRegistration ForCurrentProcess() =>
        new(new RegistryRunKeyStore(), Environment.ProcessPath ?? throw new InvalidOperationException("Process path is unknown."));

    public string Command { get; }

    /// <summary>Registered and not disabled in Task Manager.</summary>
    public bool IsEnabled =>
        !string.IsNullOrWhiteSpace(_store.GetRunValue(ValueName)) && !IsDisabledInTaskManager;

    // StartupApproved stores a binary value whose first byte is odd when disabled.
    private bool IsDisabledInTaskManager =>
        _store.GetApprovedValue(ValueName) is { Length: > 0 } value && (value[0] & 1) != 0;

    /// <summary>Registers and clears a Task Manager "Disabled" state.</summary>
    public void Enable()
    {
        Register();
        _store.DeleteApprovedValue(ValueName);
    }

    /// <summary>Writes the Run entry but keeps the user's Task Manager choice.</summary>
    public void Register() => _store.SetRunValue(ValueName, Command);

    public void Disable()
    {
        _store.DeleteRunValue(ValueName);
        _store.DeleteApprovedValue(ValueName);
    }
}

public sealed class RegistryRunKeyStore : IRunKeyStore
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public string? GetRunValue(string name)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(name) as string;
    }

    public void SetRunValue(string name, string command)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(name, command, RegistryValueKind.String);
    }

    public void DeleteRunValue(string name) => Delete(RunKey, name);

    public byte[]? GetApprovedValue(string name)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        return key?.GetValue(name) as byte[];
    }

    public void DeleteApprovedValue(string name) => Delete(ApprovedKey, name);

    private static void Delete(string subKey, string name)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}
