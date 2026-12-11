using System.Text.Json.Serialization;

namespace TsundereRoute.UI.Core.Models;

public static class TraceVerdictKind
{
    public const string Collecting = "collecting";
    public const string Healthy = "healthy";
    public const string LocalNetwork = "local_network";
    public const string IspOrBeyond = "isp_or_beyond";
    public const string DestinationUnanswered = "destination_unanswered";
}

public sealed record TraceStartRequest
{
    [JsonPropertyName("target")]
    public string Target { get; init; } = string.Empty;

    [JsonPropertyName("adapters")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Adapters { get; init; }

    [JsonPropertyName("max_hops")]
    public int MaxHops { get; init; } = 30;
}

public sealed record TraceHopStats
{
    [JsonPropertyName("hop")]
    public int Hop { get; init; }

    [JsonPropertyName("address")]
    public string Address { get; init; } = "*";

    [JsonPropertyName("hostname")]
    public string Hostname { get; init; } = string.Empty;

    [JsonPropertyName("sent")]
    public int Sent { get; init; }

    [JsonPropertyName("received")]
    public int Received { get; init; }

    [JsonPropertyName("loss_pct")]
    public double LossPct { get; init; }

    [JsonPropertyName("last_ms")]
    public double LastMs { get; init; } = -1;

    [JsonPropertyName("avg_ms")]
    public double AvgMs { get; init; } = -1;

    [JsonPropertyName("best_ms")]
    public double BestMs { get; init; } = -1;

    [JsonPropertyName("worst_ms")]
    public double WorstMs { get; init; } = -1;

    [JsonPropertyName("jitter_ms")]
    public double JitterMs { get; init; } = -1;
}

public sealed record TraceVerdict
{
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = TraceVerdictKind.Collecting;

    [JsonPropertyName("hop")]
    public int Hop { get; init; }
}

public sealed record TraceSessionStatus
{
    private readonly IReadOnlyList<TraceHopStats> _hops = [];

    [JsonPropertyName("adapter")]
    public string Adapter { get; init; } = string.Empty;

    [JsonPropertyName("source_ip")]
    public string SourceIp { get; init; } = string.Empty;

    [JsonPropertyName("blocked")]
    public bool Blocked { get; init; }

    [JsonPropertyName("rounds")]
    public int Rounds { get; init; }

    [JsonPropertyName("reached")]
    public bool Reached { get; init; }

    [JsonPropertyName("verdict")]
    public TraceVerdict Verdict { get; init; } = new();

    [JsonPropertyName("hops")]
    public IReadOnlyList<TraceHopStats> Hops
    {
        get => _hops;
        init => _hops = value ?? [];
    }

    [JsonPropertyName("last_error")]
    public string LastError { get; init; } = string.Empty;
}

public sealed record TraceStatus
{
    private readonly IReadOnlyList<TraceSessionStatus> _sessions = [];

    [JsonPropertyName("running")]
    public bool Running { get; init; }

    [JsonPropertyName("gen")]
    public long Gen { get; init; }

    [JsonPropertyName("target")]
    public string Target { get; init; } = string.Empty;

    [JsonPropertyName("target_ip")]
    public string TargetIp { get; init; } = string.Empty;

    [JsonPropertyName("max_hops")]
    public int MaxHops { get; init; } = 30;

    [JsonPropertyName("started_at_ms")]
    public long StartedAtMs { get; init; }

    [JsonPropertyName("updated_at_ms")]
    public long UpdatedAtMs { get; init; }

    [JsonPropertyName("sessions")]
    public IReadOnlyList<TraceSessionStatus> Sessions
    {
        get => _sessions;
        init => _sessions = value ?? [];
    }
}

public sealed record TracerouteState
{
    public const int MaxRecentTargets = 5;
    public const int DefaultMaxHops = 30;

    private readonly IReadOnlyList<string> _recentTargets = [];

    [JsonPropertyName("recent_targets")]
    public IReadOnlyList<string> RecentTargets
    {
        get => _recentTargets;
        init => _recentTargets = value ?? [];
    }

    [JsonPropertyName("max_hops")]
    public int MaxHops { get; init; } = DefaultMaxHops;
}
