using System.Text.Json;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Notifications;
using TsundereRoute.UI.Core.Updates;
using TsundereRoute.UI.Core.Widget;

namespace TsundereRoute.UI.Core.Services;

public sealed class WindowStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly object _sync = new();
    private readonly string _filePath;

    public WindowStateStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(RuntimeInfoProvider.GetDefaultDataDirectory(), "ui-state.json")
            : filePath;
    }

    public WindowBoundsState? Load()
    {
        lock (_sync)
        {
            return LoadCore();
        }
    }

    public void Save(WindowBoundsState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        lock (_sync)
        {
            WindowBoundsState toWrite = state;
            if (toWrite.Widget is null || toWrite.Update is null || toWrite.Notifications is null)
            {
                WindowBoundsState? existing = LoadCore();
                toWrite = toWrite with
                {
                    Widget = toWrite.Widget ?? existing?.Widget,
                    Update = toWrite.Update ?? existing?.Update,
                    Notifications = toWrite.Notifications ?? existing?.Notifications
                };
            }

            WriteCore(toWrite);
        }
    }

    public WidgetWindowState? LoadWidgetState()
    {
        lock (_sync)
        {
            return LoadCore()?.Widget;
        }
    }

    public void SaveWidgetState(WidgetWindowState widgetState)
    {
        ArgumentNullException.ThrowIfNull(widgetState);

        lock (_sync)
        {
            WindowBoundsState existing = LoadCore() ?? new WindowBoundsState();
            WriteCore(existing with { Widget = widgetState });
        }
    }

    public UpdateState LoadUpdateState()
    {
        lock (_sync)
        {
            return LoadCore()?.Update ?? new UpdateState();
        }
    }

    public void UpdateUpdateState(Func<UpdateState, UpdateState> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        lock (_sync)
        {
            WindowBoundsState existing = LoadCore() ?? new WindowBoundsState();
            WriteCore(existing with { Update = change(existing.Update ?? new UpdateState()) });
        }
    }

    public NotificationPreferences LoadNotificationPreferences()
    {
        lock (_sync)
        {
            return LoadCore()?.Notifications ?? new NotificationPreferences();
        }
    }

    public void UpdateNotificationPreferences(Func<NotificationPreferences, NotificationPreferences> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        lock (_sync)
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
            return JsonSerializer.Deserialize<WindowBoundsState>(json, JsonOptions);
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

            string json = JsonSerializer.Serialize(state, JsonOptions);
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
