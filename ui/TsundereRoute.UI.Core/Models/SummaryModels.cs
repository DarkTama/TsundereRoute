using System.Text.Json.Serialization;

namespace TsundereRoute.UI.Core.Models;

public sealed record HealthResponse
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;

    [JsonPropertyName("is_admin")]
    public bool IsAdmin { get; init; }
}

public sealed record SummarySnapshot
{
    [JsonPropertyName("mode")]
    public string Mode { get; init; } = LinkMode.Auto;

    [JsonPropertyName("active_link")]
    public string ActiveLink { get; init; } = ActiveLinkKind.None;

    [JsonPropertyName("failover_policy")]
    public string FailoverPolicy { get; init; } = FailoverPolicyKind.Auto;

    [JsonPropertyName("primary_name")]
    public string PrimaryName { get; init; } = string.Empty;

    [JsonPropertyName("secondary_name")]
    public string SecondaryName { get; init; } = string.Empty;

    [JsonPropertyName("primary_state")]
    public string PrimaryState { get; init; } = ProbeStateKind.Unknown;

    [JsonPropertyName("secondary_state")]
    public string SecondaryState { get; init; } = ProbeStateKind.Unknown;

    [JsonPropertyName("latency_ms")]
    public double LatencyMs { get; init; }

    [JsonPropertyName("pending")]
    public bool Pending { get; init; }

    [JsonPropertyName("active_ssid")]
    public string ActiveSsid { get; init; } = string.Empty;
}

public sealed record AdapterInfo
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; init; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; init; } = "other";

    [JsonPropertyName("status")]
    public string Status { get; init; } = "down";

    [JsonPropertyName("ipv4")]
    public IReadOnlyList<string> Ipv4 { get; init; } = [];

    [JsonPropertyName("gateway")]
    public string Gateway { get; init; } = string.Empty;

    [JsonPropertyName("is_primary")]
    public bool IsPrimary { get; init; }

    [JsonPropertyName("is_secondary")]
    public bool IsSecondary { get; init; }
}
