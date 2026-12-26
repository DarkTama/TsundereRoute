using System.Text.Json.Serialization;

namespace TsundereRoute.UI.Core.Widget;

public sealed record WidgetWindowState
{
    public const int DefaultOpacityPercent = 100;
    public static readonly int[] AllowedOpacityPercents = [100, 85, 70];

    [JsonPropertyName("x")]
    public int? X { get; init; }

    [JsonPropertyName("y")]
    public int? Y { get; init; }

    [JsonPropertyName("is_expanded")]
    public bool IsExpanded { get; init; }

    [JsonPropertyName("opacity_percent")]
    public int OpacityPercent { get; init; } = DefaultOpacityPercent;

    [JsonPropertyName("is_locked")]
    public bool IsLocked { get; init; }

    /// <summary>Step aside while a fullscreen app is on the widget's monitor. Off by default.</summary>
    [JsonPropertyName("hide_in_fullscreen")]
    public bool HideInFullscreen { get; init; }

    [JsonPropertyName("is_open")]
    public bool IsOpen { get; init; }

    [JsonPropertyName("pinned_target_ids")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? PinnedTargetIds { get; init; }

    [JsonPropertyName("ignored_target_ids")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? IgnoredTargetIds { get; init; }

    [JsonIgnore]
    public bool HasPosition => X.HasValue && Y.HasValue;

    public static int NormalizeOpacityPercent(int opacityPercent) =>
        opacityPercent switch
        {
            <= 77 => 70,
            <= 92 => 85,
            _ => 100
        };
}
