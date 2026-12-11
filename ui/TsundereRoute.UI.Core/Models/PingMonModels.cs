using System.Text.Json.Serialization;

namespace TsundereRoute.UI.Core.Models;

public sealed record PingMonStats
{
    [JsonPropertyName("sent")]
    public int Sent { get; init; }

    [JsonPropertyName("ok")]
    public int Ok { get; init; }

    [JsonPropertyName("failed")]
    public int Failed { get; init; }

    [JsonPropertyName("loss_pct")]
    public double LossPct { get; init; }

    [JsonPropertyName("last_ms")]
    public double LastMs { get; init; } = -1;

    [JsonPropertyName("avg_ms")]
    public double AvgMs { get; init; } = -1;

    [JsonPropertyName("min_ms")]
    public double MinMs { get; init; } = -1;

    [JsonPropertyName("max_ms")]
    public double MaxMs { get; init; } = -1;

    [JsonPropertyName("jitter_ms")]
    public double JitterMs { get; init; } = -1;
}

public sealed record PingMonTargetStatus
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("ip")]
    public string Ip { get; init; } = string.Empty;

    [JsonPropertyName("display")]
    public string Display { get; init; } = string.Empty;

    [JsonPropertyName("stats")]
    public PingMonStats Stats { get; init; } = new();

    [JsonPropertyName("ok_total")]
    public ulong OkTotal { get; init; }

    [JsonPropertyName("fail_total")]
    public ulong FailTotal { get; init; }

    [JsonPropertyName("last_status")]
    public string LastStatus { get; init; } = string.Empty;

    [JsonPropertyName("last_code")]
    public uint LastCode { get; init; }

    [JsonPropertyName("blocked")]
    public bool Blocked { get; init; }

    [JsonPropertyName("note")]
    public string? Note { get; init; }

    [JsonPropertyName("samples")]
    public int Samples { get; init; }
}

public sealed record PingMonStatus
{
    [JsonPropertyName("running")]
    public bool Running { get; init; }

    [JsonPropertyName("gen")]
    public long Gen { get; init; }

    [JsonPropertyName("now_ms")]
    public long NowMs { get; init; }

    [JsonPropertyName("preset")]
    public string Preset { get; init; } = string.Empty;

    [JsonPropertyName("interval_ms")]
    public int IntervalMs { get; init; }

    [JsonPropertyName("timeout_ms")]
    public int TimeoutMs { get; init; }

    [JsonPropertyName("source")]
    public string Source { get; init; } = "auto";

    [JsonPropertyName("adapters")]
    public IReadOnlyList<string>? Adapters { get; init; }

    [JsonPropertyName("rate_warning")]
    public string? RateWarning { get; init; }

    [JsonPropertyName("log_mode")]
    public string LogMode { get; init; } = string.Empty;

    [JsonPropertyName("log_dir")]
    public string? LogDir { get; init; }

    [JsonPropertyName("log_error")]
    public string? LogError { get; init; }

    [JsonPropertyName("log_dropped")]
    public ulong LogDropped { get; init; }

    [JsonPropertyName("ok_total")]
    public ulong OkTotal { get; init; }

    [JsonPropertyName("fail_total")]
    public ulong FailTotal { get; init; }

    [JsonPropertyName("wifi_signal_percent")]
    public int? WifiSignalPercent { get; init; }

    private readonly IReadOnlyList<PingMonTargetStatus> _targets = [];

    [JsonPropertyName("targets")]
    public IReadOnlyList<PingMonTargetStatus> Targets
    {
        get => _targets;
        init => _targets = value ?? [];
    }
}

public sealed record PingVpnChange(
    [property: JsonPropertyName("t")] long TimestampMs,
    [property: JsonPropertyName("vpn")] string Vpn);

public sealed record PingMonHistoryResponse
{
    private readonly IReadOnlyList<double[]> _samples = [];
    private readonly IReadOnlyList<PingVpnChange> _vpnChanges = [];

    [JsonPropertyName("samples")]
    public IReadOnlyList<double[]> Samples
    {
        get => _samples;
        init => _samples = value ?? [];
    }

    [JsonPropertyName("vpn_changes")]
    public IReadOnlyList<PingVpnChange> VpnChanges
    {
        get => _vpnChanges;
        init => _vpnChanges = value ?? [];
    }
}

public sealed record PingMonStreamPayload
{
    private readonly Dictionary<string, List<double[]>> _delta = [];
    private readonly PingMonStatus _status = new();
    private readonly IReadOnlyList<PingVpnChange> _vpnChanges = [];

    [JsonPropertyName("delta")]
    public Dictionary<string, List<double[]>> Delta
    {
        get => _delta;
        init => _delta = value ?? [];
    }

    [JsonPropertyName("vpn_changes")]
    public IReadOnlyList<PingVpnChange> VpnChanges
    {
        get => _vpnChanges;
        init => _vpnChanges = value ?? [];
    }

    [JsonPropertyName("status")]
    public PingMonStatus Status
    {
        get => _status;
        init => _status = value ?? new();
    }
}

public sealed record PingMonPresetSaveRequest
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("targets")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Targets { get; init; }
}

public sealed record PingMonPresetDeleteRequest
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;
}
