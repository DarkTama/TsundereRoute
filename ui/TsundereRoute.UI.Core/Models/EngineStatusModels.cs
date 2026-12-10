using System.Text.Json.Serialization;

namespace TsundereRoute.UI.Core.Models;

public sealed record ProbeSample
{
    [JsonPropertyName("timestamp")]
    public DateTimeOffset Timestamp { get; init; }

    [JsonPropertyName("latency_ms")]
    public double LatencyMs { get; init; }

    [JsonPropertyName("success")]
    public bool Success { get; init; }
}

public sealed record InterfaceStats
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("configured_name")]
    public string ConfiguredName { get; init; } = string.Empty;

    [JsonPropertyName("ip")]
    public string Ip { get; init; } = string.Empty;

    [JsonPropertyName("gateway_ip")]
    public string GatewayIp { get; init; } = string.Empty;

    [JsonPropertyName("state")]
    public string State { get; init; } = ProbeStateKind.Unknown;

    [JsonPropertyName("metric")]
    public int Metric { get; init; }

    [JsonPropertyName("consecutive_failures")]
    public int ConsecutiveFailures { get; init; }

    [JsonPropertyName("consecutive_successes")]
    public int ConsecutiveSuccesses { get; init; }

    [JsonPropertyName("latency_ms")]
    public double LatencyMs { get; init; }

    [JsonPropertyName("avg_latency_ms")]
    public double AvgLatencyMs { get; init; }

    [JsonPropertyName("min_latency_ms")]
    public double MinLatencyMs { get; init; }

    [JsonPropertyName("max_latency_ms")]
    public double MaxLatencyMs { get; init; }

    [JsonPropertyName("packet_loss")]
    public double PacketLoss { get; init; }

    [JsonPropertyName("last_check")]
    public DateTimeOffset LastCheck { get; init; }

    [JsonPropertyName("last_error")]
    public string LastError { get; init; } = string.Empty;

    [JsonPropertyName("probe_mode")]
    public string ProbeMode { get; init; } = string.Empty;

    [JsonPropertyName("vpn_detected")]
    public string VpnDetected { get; init; } = string.Empty;

    private readonly IReadOnlyList<ProbeSample> _history = [];

    [JsonPropertyName("history")]
    public IReadOnlyList<ProbeSample> History
    {
        get => _history;
        init => _history = value ?? [];
    }
}

public sealed record Recommendation
{
    [JsonPropertyName("action")]
    public string Action { get; init; } = string.Empty;

    [JsonPropertyName("target")]
    public string Target { get; init; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("message")]
    public string Message { get; init; } = string.Empty;

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed record EngineEvent
{
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("timestamp")]
    public DateTimeOffset Timestamp { get; init; }

    [JsonPropertyName("level")]
    public string Level { get; init; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("message")]
    public string Message { get; init; } = string.Empty;

    [JsonPropertyName("quote")]
    public string Quote { get; init; } = string.Empty;
}

public sealed record SystemInterfaceInfo
{
    [JsonPropertyName("index")]
    public int Index { get; init; }

    [JsonPropertyName("metric")]
    public int Metric { get; init; }

    [JsonPropertyName("mtu")]
    public int Mtu { get; init; }

    [JsonPropertyName("state")]
    public string State { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;
}

public sealed record EngineStatus
{
    [JsonPropertyName("mode")]
    public string Mode { get; init; } = LinkMode.Auto;

    [JsonPropertyName("active_link")]
    public string ActiveLink { get; init; } = ActiveLinkKind.None;

    [JsonPropertyName("failover_policy")]
    public string FailoverPolicy { get; init; } = FailoverPolicyKind.Auto;

    [JsonPropertyName("pending_recommendation")]
    public Recommendation? PendingRecommendation { get; init; }

    [JsonPropertyName("tsundere_quote")]
    public string TsundereQuote { get; init; } = string.Empty;

    [JsonPropertyName("is_admin")]
    public bool IsAdmin { get; init; }

    [JsonPropertyName("uptime_seconds")]
    public ulong UptimeSeconds { get; init; }

    [JsonPropertyName("primary")]
    public InterfaceStats? Primary { get; init; }

    [JsonPropertyName("secondary")]
    public InterfaceStats? Secondary { get; init; }

    [JsonPropertyName("wifi_current_ssid")]
    public string WifiCurrentSsid { get; init; } = string.Empty;

    [JsonPropertyName("wifi_ssid_status")]
    public string WifiSsidStatus { get; init; } = string.Empty;

    [JsonPropertyName("wifi_profiles")]
    public IReadOnlyList<string>? WifiProfiles { get; init; }

    [JsonPropertyName("wifi_roaming_active")]
    public bool WifiRoamingActive { get; init; }

    [JsonPropertyName("wifi_roaming_status")]
    public string WifiRoamingStatus { get; init; } = string.Empty;

    [JsonPropertyName("wifi_preferred_ssid")]
    public string WifiPreferredSsid { get; init; } = string.Empty;

    [JsonPropertyName("auto_wifi_roaming")]
    public bool AutoWifiRoaming { get; init; }

    [JsonPropertyName("wifi_priority_ssids")]
    public IReadOnlyList<string>? WifiPrioritySsids { get; init; }

    [JsonPropertyName("recent_events")]
    public IReadOnlyList<EngineEvent>? RecentEvents { get; init; }

    [JsonPropertyName("interfaces_system")]
    public IReadOnlyList<SystemInterfaceInfo>? InterfacesSystem { get; init; }
}

public sealed record ModeRequest
{
    [JsonPropertyName("mode")]
    public string Mode { get; init; } = LinkMode.Auto;
}

public sealed record ActionRequest
{
    [JsonPropertyName("cmd")]
    public string Cmd { get; init; } = string.Empty;

    [JsonPropertyName("ssid")]
    public string Ssid { get; init; } = string.Empty;
}

public sealed record ActionResponse
{
    [JsonPropertyName("status")]
    public string Status { get; init; } = string.Empty;

    [JsonPropertyName("cmd")]
    public string Cmd { get; init; } = string.Empty;

    [JsonPropertyName("engine_status")]
    public EngineStatus? EngineStatus { get; init; }
}

public sealed record WifiConnectRequest
{
    [JsonPropertyName("profile")]
    public string Profile { get; init; } = string.Empty;

    [JsonPropertyName("ssid")]
    public string Ssid { get; init; } = string.Empty;
}

public sealed record WifiConnectResponse
{
    [JsonPropertyName("status")]
    public string Status { get; init; } = string.Empty;

    [JsonPropertyName("message")]
    public string Message { get; init; } = string.Empty;
}

public sealed record ClearEventsResponse
{
    [JsonPropertyName("status")]
    public string Status { get; init; } = string.Empty;
}
