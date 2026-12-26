using System.Text.Json;
using TsundereRoute.UI.Core.Json;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Notifications;
using TsundereRoute.UI.Core.Updates;
using TsundereRoute.UI.Core.Widget;

namespace TsundereRoute.UI.Core.Services;

public sealed class WindowStateStore
{

    private readonly object _sync = new();
    private readonly string _filePath;
    private readonly Mutex _processMutex;

    /// <summary>
    /// Takes the in-process lock and a per-file named mutex, so the UI and the tray
    /// (separate processes sharing ui-state.json) do not overwrite each other's changes.
    /// </summary>
    private ProcessLock EnterLock() => new(_sync, _processMutex);

    private sealed class ProcessLock : IDisposable
    {
        private readonly object _gate;
        private readonly Mutex _mutex;
        private bool _ownsMutex;

        public ProcessLock(object gate, Mutex mutex)
        {
            _gate = gate;
            _mutex = mutex;
            Monitor.Enter(_gate);
            try
            {
                _ownsMutex = _mutex.WaitOne(TimeSpan.FromSeconds(2));
            }
            catch (AbandonedMutexException)
            {
                _ownsMutex = true;
            }
        }

        public void Dispose()
        {
            if (_ownsMutex)
            {
                _mutex.ReleaseMutex();
            }

            Monitor.Exit(_gate);
        }
    }


    public WindowStateStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(RuntimeInfoProvider.GetDefaultDataDirectory(), "ui-state.json")
            : filePath;
        _processMutex = new Mutex(false, "Local\\TsundereRoute.UiState." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(_filePath).ToUpperInvariant())))[..16]);
    }

    public WindowBoundsState? Load()
    {
        using (EnterLock())
        {
            return LoadCore();
        }
    }

    public void Save(WindowBoundsState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        using (EnterLock())
        {
            WindowBoundsState toWrite = state;
            if (toWrite.Widget is null || toWrite.Update is null || toWrite.Traceroute is null || toWrite.PingTracer is null || toWrite.Notifications is null || toWrite.LastPage is null)
            {
                WindowBoundsState? existing = LoadCore();
                toWrite = toWrite with
                {
                    Widget = toWrite.Widget ?? existing?.Widget,
                    Update = toWrite.Update ?? existing?.Update,
                    Traceroute = toWrite.Traceroute ?? existing?.Traceroute,
                    PingTracer = toWrite.PingTracer ?? existing?.PingTracer,
                    Notifications = toWrite.Notifications ?? existing?.Notifications,
                    LastPage = toWrite.LastPage ?? existing?.LastPage
                };
            }

            WriteCore(toWrite);
        }
    }

    public WidgetWindowState? LoadWidgetState()
    {
        using (EnterLock())
        {
            return LoadCore()?.Widget;
        }
    }

    public void SaveWidgetState(WidgetWindowState widgetState)
    {
        ArgumentNullException.ThrowIfNull(widgetState);

        using (EnterLock())
        {
            WindowBoundsState existing = LoadCore() ?? new WindowBoundsState();
            WriteCore(existing with { Widget = widgetState });
        }
    }

    public UpdateState LoadUpdateState()
    {
        using (EnterLock())
        {
            return LoadCore()?.Update ?? new UpdateState();
        }
    }

    public void UpdateUpdateState(Func<UpdateState, UpdateState> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        using (EnterLock())
        {
            WindowBoundsState existing = LoadCore() ?? new WindowBoundsState();
            WriteCore(existing with { Update = change(existing.Update ?? new UpdateState()) });
        }
    }

    public TracerouteState LoadTracerouteState()
    {
        using (EnterLock())
        {
            return LoadCore()?.Traceroute ?? new TracerouteState();
        }
    }

    public void SaveTracerouteState(TracerouteState tracerouteState)
    {
        ArgumentNullException.ThrowIfNull(tracerouteState);

        using (EnterLock())
        {
            WindowBoundsState existing = LoadCore() ?? new WindowBoundsState();
            WriteCore(existing with { Traceroute = tracerouteState });
        }
    }

    public TracerouteState RecordTracerouteTarget(string target, int maxHops)
    {
        string trimmed = target?.Trim() ?? string.Empty;
        int normalizedMaxHops = Math.Clamp(maxHops, 1, 64);

        using (EnterLock())
        {
            WindowBoundsState existing = LoadCore() ?? new WindowBoundsState();
            TracerouteState current = existing.Traceroute ?? new TracerouteState();

            List<string> updated = [];
            if (!string.IsNullOrEmpty(trimmed))
            {
                updated.Add(trimmed);
            }

            foreach (string item in current.RecentTargets)
            {
                if (string.IsNullOrWhiteSpace(item) ||
                    string.Equals(item, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                updated.Add(item);
                if (updated.Count >= TracerouteState.MaxRecentTargets)
                {
                    break;
                }
            }

            TracerouteState next = new()
            {
                RecentTargets = updated,
                MaxHops = normalizedMaxHops
            };
            WriteCore(existing with { Traceroute = next });
            return next;
        }
    }

    public PingTracerUiState LoadPingTracerState()
    {
        using (EnterLock())
        {
            return LoadCore()?.PingTracer ?? new PingTracerUiState();
        }
    }

    public void SavePingTracerState(PingTracerUiState pingTracerState)
    {
        ArgumentNullException.ThrowIfNull(pingTracerState);

        using (EnterLock())
        {
            WindowBoundsState existing = LoadCore() ?? new WindowBoundsState();
            WriteCore(existing with { PingTracer = pingTracerState });
        }
    }

    /// <summary>The page key the main window last showed; null when never saved.</summary>
    public string? LoadLastPage()
    {
        using (EnterLock())
        {
            return LoadCore()?.LastPage;
        }
    }

    public void SaveLastPage(string pageKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pageKey);

        using (EnterLock())
        {
            WindowBoundsState existing = LoadCore() ?? new WindowBoundsState();
            WriteCore(existing with { LastPage = pageKey });
        }
    }

    public NotificationPreferences LoadNotificationPreferences()
    {
        using (EnterLock())
        {
            return LoadCore()?.Notifications ?? new NotificationPreferences();
        }
    }

    public void UpdateNotificationPreferences(Func<NotificationPreferences, NotificationPreferences> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        using (EnterLock())
        {
            WindowBoundsState existing = LoadCore() ?? new WindowBoundsState();
            WriteCore(existing with { Notifications = change(existing.Notifications ?? new NotificationPreferences()) });
        }
    }

    private WindowBoundsState? LoadCore()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return null;
            }

            string json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize(json, StateJsonContext.Default.WindowBoundsState);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void WriteCore(WindowBoundsState state)
    {
        try
        {
            string? directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string json = JsonSerializer.Serialize(state, StateJsonContext.Default.WindowBoundsState);
            string tempPath = _filePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _filePath, overwrite: true);
        }
        catch (Exception)
        {
            // Non-critical preference persistence; ignore IO errors.
        }
    }
}
