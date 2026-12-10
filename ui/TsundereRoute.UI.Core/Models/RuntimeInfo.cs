using System.Text.Json.Serialization;

namespace TsundereRoute.UI.Core.Models;

public sealed record RuntimeInfo
{
    [JsonPropertyName("base_url")]
    public string BaseUrl { get; init; } = string.Empty;

    [JsonPropertyName("token")]
    public string Token { get; init; } = string.Empty;

    [JsonPropertyName("pid")]
    public int Pid { get; init; }

    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;
}
