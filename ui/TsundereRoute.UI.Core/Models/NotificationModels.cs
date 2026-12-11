using System.Text.Json.Serialization;

namespace TsundereRoute.UI.Core.Models;

/// <summary>Payload of the "notification" SSE event; texts are already localized.</summary>
public sealed record BackendNotification
{
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("body")]
    public string Body { get; init; } = string.Empty;

    [JsonPropertyName("action")]
    public string? Action { get; init; }

    [JsonPropertyName("action_label")]
    public string? ActionLabel { get; init; }

    [JsonPropertyName("dismiss_label")]
    public string? DismissLabel { get; init; }

    [JsonPropertyName("ssid")]
    public string? Ssid { get; init; }

    [JsonPropertyName("quote")]
    public string? Quote { get; init; }
}

public static class NotificationKinds
{
    public const string Failover = "failover";
    public const string FailoverAsk = "failover_ask";
    public const string Recovered = "recovered";
    public const string RecoveredAsk = "recovered_ask";
    public const string WifiRoamAsk = "wifi_roam_ask";
    public const string Summary = "summary";
}

public static class NotificationActions
{
    public const string Dismiss = "dismiss";

    /// <summary>The POST /api/action command for a notification button, or null.</summary>
    public static string? ToApiCommand(string? action) => action switch
    {
        "switch-to-secondary" => "switch_secondary",
        "switch-to-primary" => "switch_primary",
        "roam-wifi" => "roam_wifi",
        Dismiss => "ignore",
        _ => null
    };
}
