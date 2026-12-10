using System.Text.Json;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Services;

public sealed class WindowStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath;

    public WindowStateStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(RuntimeInfoProvider.GetDefaultDataDirectory(), "ui-state.json")
            : filePath;
    }

    public WindowBoundsState? Load()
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

    public void Save(WindowBoundsState state)
    {
        try
        {
            string? directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string json = JsonSerializer.Serialize(state, JsonOptions);
            File.WriteAllText(_filePath, json);
        }
        catch (Exception)
        {
            // Non-critical preference persistence; ignore IO errors.
        }
    }
}
