using System.Text.Json.Serialization;

namespace TsundereRoute.UI.Core.Models;

public sealed record HistoryResponse
{
    [JsonPropertyName("days")]
    public int Days { get; init; }

    [JsonPropertyName("primary_name")]
    public string PrimaryName { get; init; } = string.Empty;

    [JsonPropertyName("secondary_name")]
    public string SecondaryName { get; init; } = string.Empty;

    [JsonPropertyName("history")]
    public IReadOnlyList<HistoryDay> History { get; init; } = [];
}

public sealed record HistoryDay
{
    [JsonPropertyName("date")]
    public string Date { get; init; } = string.Empty;

    [JsonPropertyName("links")]
    public IReadOnlyList<HistoryLinkEntry> Links { get; init; } = [];
}

public sealed record HistoryLinkEntry
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("role")]
    public string Role { get; init; } = string.Empty;

    [JsonPropertyName("failovers")]
    public int Failovers { get; init; }

    [JsonPropertyName("downtime_sec")]
    public long DowntimeSec { get; init; }

    [JsonPropertyName("rto_count")]
    public int RtoCount { get; init; }
}
