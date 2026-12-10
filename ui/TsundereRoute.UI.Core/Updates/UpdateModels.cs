using System.Text.Json.Serialization;

namespace TsundereRoute.UI.Core.Updates;

/// <summary>A newer release whose installer and checksum may be downloaded.</summary>
public sealed record ReleaseInfo
{
    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;

    [JsonPropertyName("notes_url")]
    public string NotesUrl { get; init; } = string.Empty;

    [JsonPropertyName("setup_url")]
    public string SetupUrl { get; init; } = string.Empty;

    [JsonPropertyName("checksum_url")]
    public string ChecksumUrl { get; init; } = string.Empty;

    [JsonIgnore]
    public string SetupFileName => UpdateService.SetupFileNameFor(Version);
}

/// <summary>Per-user update preferences, kept in ui-state.json.</summary>
public sealed record UpdateState
{
    [JsonPropertyName("auto_check")]
    public bool AutoCheck { get; init; } = true;

    [JsonPropertyName("last_check_utc")]
    public DateTimeOffset? LastCheckUtc { get; init; }

    [JsonPropertyName("available")]
    public ReleaseInfo? Available { get; init; }
}

public enum UpdateFailure
{
    Network,
    RateLimited,
    BadResponse,
    ChecksumMismatch,
    LaunchFailed
}

public sealed class UpdateException : Exception
{
    public UpdateException(UpdateFailure failure, string message, Exception? inner = null)
        : base(message, inner)
    {
        Failure = failure;
    }

    public UpdateFailure Failure { get; }
}
