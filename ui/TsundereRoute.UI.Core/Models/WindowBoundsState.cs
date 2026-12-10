using System.Text.Json.Serialization;

namespace TsundereRoute.UI.Core.Models;

public sealed record WindowBoundsState
{
    [JsonPropertyName("x")]
    public int X { get; init; }

    [JsonPropertyName("y")]
    public int Y { get; init; }

    [JsonPropertyName("width")]
    public int Width { get; init; }

    [JsonPropertyName("height")]
    public int Height { get; init; }

    [JsonPropertyName("is_maximized")]
    public bool IsMaximized { get; init; }
}
