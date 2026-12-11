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

    /// <summary>Whose settings the service uses; empty in foreground mode.</summary>
    [JsonPropertyName("active_user")]
    public string ActiveUser { get; init; } = string.Empty;
}

public sealed record SummarySnapshot
{
    [JsonPropertyName("mode")]
    public string Mode { get; init; } = LinkMode.Auto;

    [JsonPropertyName("active_link")]
    public string ActiveLink { get; init; } = ActiveLinkKind.None;

    [JsonPropertyName("failover_policy")]
    public string FailoverPolicy { get; init; } = FailoverPolicyKind.Auto;

    /// <summary>No primary adapter is configured; Wi-Fi is the only link.</summary>
    [JsonPropertyName("wifi_only")]
    public bool WifiOnly { get; init; }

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

    /// <summary>Dashboard line for the current state; empty when quotes are off.</summary>
    [JsonPropertyName("quote")]
    public string Quote { get; init; } = string.Empty;
}

public sealed record AdapterInfo
{
    private readonly string _name = string.Empty;
    private readonly string _description = string.Empty;
    private readonly string _type = "other";
    private readonly string _status = "down";
    private readonly IReadOnlyList<string> _ipv4 = [];
    private readonly string _gateway = string.Empty;

    [JsonPropertyName("name")]
    public string Name
    {
        get => _name;
        init => _name = value ?? string.Empty;
    }

    /// <summary>True for virtual or tunnel adapters (hidden in Settings unless "show all" is on).</summary>
    [JsonPropertyName("virtual")]
    public bool Virtual { get; init; }

    [JsonPropertyName("description")]
    public string Description
    {
        get => _description;
        init => _description = value ?? string.Empty;
    }

    [JsonPropertyName("type")]
    public string Type
    {
        get => _type;
        init => _type = value ?? "other";
    }

    [JsonPropertyName("status")]
    public string Status
    {
        get => _status;
        init => _status = value ?? "down";
    }

    [JsonPropertyName("ipv4")]
    public IReadOnlyList<string> Ipv4
    {
        get => _ipv4;
        init => _ipv4 = value ?? [];
    }

    [JsonPropertyName("gateway")]
    public string Gateway
    {
        get => _gateway;
        init => _gateway = value ?? string.Empty;
    }

    [JsonPropertyName("is_primary")]
    public bool IsPrimary { get; init; }

    [JsonPropertyName("is_secondary")]
    public bool IsSecondary { get; init; }
}
