using System.Text.Json.Serialization;
using TsundereRoute.UI.Core.Updates;
using TsundereRoute.UI.Core.Widget;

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

    [JsonPropertyName("widget")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WidgetWindowState? Widget { get; init; }

    [JsonPropertyName("update")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UpdateState? Update { get; init; }

    [JsonPropertyName("traceroute")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TracerouteState? Traceroute { get; init; }
}
