using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Services;

public interface IRuntimeInfoProvider : IDisposable
{
    RuntimeInfo? Current { get; }
    string? BaseUrl { get; }
    string? Token { get; }
    bool IsBackendRunning { get; }
    event EventHandler<RuntimeInfo?>? Changed;
    RuntimeInfo? Refresh();
}

public sealed class RuntimeInfoProvider : IRuntimeInfoProvider
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint StillActive = 259;
    private const int ErrorAccessDenied = 5;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IReadOnlyList<string> _runtimeFilePaths;
    private readonly Func<int, bool> _isProcessAlive;
    private readonly object _sync = new();
    private readonly bool _watchFile;

    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private Timer? _debounceTimer;
    private RuntimeInfo? _current;
    private bool _disposed;

    public RuntimeInfoProvider(
        string? runtimeFilePath = null,
        Func<int, bool>? isProcessAlive = null,
        bool watchFile = true,
        IReadOnlyList<string>? runtimeFilePaths = null)
    {
        _runtimeFilePaths = !string.IsNullOrWhiteSpace(runtimeFilePath)
            ? new[] { runtimeFilePath }
            : runtimeFilePaths ?? GetDefaultRuntimeFilePaths();
        _isProcessAlive = isProcessAlive ?? DefaultIsProcessAlive;
        _watchFile = watchFile;

        RefreshInternal(raiseEventIfChanged: false);
        if (_watchFile)
        {
            TryStartWatchers();
        }
    }

    public static string GetDefaultDataDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TsundereRoute");

    /// <summary>
    /// The Windows service's file under ProgramData, then the per-user file of a
    /// foreground (development) backend.
    /// </summary>
    public static IReadOnlyList<string> GetDefaultRuntimeFilePaths() => new[]
    {
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "TsundereRoute",
            "runtime.json"),
        Path.Combine(GetDefaultDataDirectory(), "runtime.json")
    };

    public RuntimeInfo? Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public string? BaseUrl => Current?.BaseUrl;

    public string? Token => Current?.Token;

    public bool IsBackendRunning => Current is not null;

    public event EventHandler<RuntimeInfo?>? Changed;

    public RuntimeInfo? Refresh()
    {
        if (_watchFile)
        {
            TryStartWatchers();
        }

        return RefreshInternal(raiseEventIfChanged: true);
    }

    private RuntimeInfo? RefreshInternal(bool raiseEventIfChanged)
    {
        RuntimeInfo? parsed = ReadAndValidate();
        bool changed;

        lock (_sync)
        {
            changed = !Equals(_current, parsed);
            _current = parsed;
        }

        if (raiseEventIfChanged && changed)
        {
            Changed?.Invoke(this, parsed);
        }

        return parsed;
    }

    // First valid file wins; a stale one (dead PID) falls through to the next.
    private RuntimeInfo? ReadAndValidate()
    {
        foreach (string path in _runtimeFilePaths)
        {
            if (ReadAndValidate(path) is { } info)
            {
                return info;
            }
        }

        return null;
    }

    private RuntimeInfo? ReadAndValidate(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                RuntimeInfo? info = JsonSerializer.Deserialize<RuntimeInfo>(stream, JsonOptions);
                return Validate(info);
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(25);
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
            catch (JsonException)
            {
                return null;
            }
            catch (IOException)
            {
                return null;
            }
        }

        return null;
    }

    private RuntimeInfo? Validate(RuntimeInfo? info)
    {
        if (info is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(info.BaseUrl) || string.IsNullOrWhiteSpace(info.Token))
        {
            return null;
        }

        if (!Uri.TryCreate(info.BaseUrl, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        if (info.Pid <= 0 || !_isProcessAlive(info.Pid))
        {
            return null;
        }

        return info with { BaseUrl = info.BaseUrl.TrimEnd('/') };
    }

    private void TryStartWatchers()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            foreach (string path in _runtimeFilePaths)
            {
                if (_watchers.ContainsKey(path))
                {
                    continue;
                }

                string? directory = Path.GetDirectoryName(path);
                string fileName = Path.GetFileName(path);
                if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(fileName) || !Directory.Exists(directory))
                {
                    continue;
                }

                try
                {
                    FileSystemWatcher watcher = new(directory, fileName)
                    {
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.Size,
                        IncludeSubdirectories = false,
                        EnableRaisingEvents = true
                    };

                    watcher.Changed += OnFileEvent;
                    watcher.Created += OnFileEvent;
                    watcher.Deleted += OnFileEvent;
                    watcher.Renamed += OnFileEvent;
                    _watchers[path] = watcher;
                }
                catch (IOException)
                {
                    // Directory unavailable; caller refresh will retry later.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            if (_debounceTimer is null)
            {
                _debounceTimer = new Timer(_ => RefreshInternal(raiseEventIfChanged: true), null, 80, Timeout.Infinite);
            }
            else
            {
                _debounceTimer.Change(80, Timeout.Infinite);
            }
        }
    }

    public static bool DefaultIsProcessAlive(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            nint handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
            if (handle != 0)
            {
                try
                {
                    return GetExitCodeProcess(handle, out uint exitCode) && exitCode == StillActive;
                }
                finally
                {
                    CloseHandle(handle);
                }
            }

            int lastError = Marshal.GetLastWin32Error();
            if (lastError == ErrorAccessDenied)
            {
                // Elevated backend process exists even if access is denied to the UI process.
                return true;
            }
        }

        try
        {
            using Process proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            return true;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _debounceTimer?.Dispose();
            _debounceTimer = null;

            foreach (FileSystemWatcher watcher in _watchers.Values)
            {
                watcher.EnableRaisingEvents = false;
                watcher.Changed -= OnFileEvent;
                watcher.Created -= OnFileEvent;
                watcher.Deleted -= OnFileEvent;
                watcher.Renamed -= OnFileEvent;
                watcher.Dispose();
            }

            _watchers.Clear();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(nint processHandle, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);
}
