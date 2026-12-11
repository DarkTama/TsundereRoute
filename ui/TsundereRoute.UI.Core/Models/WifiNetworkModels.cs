using System.Text.Json.Serialization;

namespace TsundereRoute.UI.Core.Models;

public sealed record VisibleWifiNetwork
{
    [JsonPropertyName("ssid")]
    public string Ssid { get; init; } = string.Empty;

    [JsonPropertyName("signal_percent")]
    public int SignalPercent { get; init; }

    [JsonPropertyName("has_profile")]
    public bool HasProfile { get; init; }

    [JsonPropertyName("connected")]
    public bool Connected { get; init; }
}

public sealed record WifiNetworksResponse
{
    private readonly IReadOnlyList<VisibleWifiNetwork> _networks = [];

    [JsonPropertyName("networks")]
    public IReadOnlyList<VisibleWifiNetwork> Networks
    {
        get => _networks;
        init => _networks = value ?? [];
    }

    [JsonPropertyName("visibility_unavailable")]
    public bool VisibilityUnavailable { get; init; }

    [JsonPropertyName("reason")]
    public string Reason { get; init; } = string.Empty;
}
