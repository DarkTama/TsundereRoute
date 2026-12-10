using System.Text.Json;
using System.Text.Json.Serialization;

namespace TsundereRoute.UI.Core.Models;

public sealed class PingPreset
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("targets")]
    public List<string> Targets { get; set; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public PingPreset Clone() => new()
    {
        Name = Name,
        Targets = [.. Targets],
        ExtensionData = ExtensionData is null ? null : new Dictionary<string, JsonElement>(ExtensionData)
    };
}

public sealed class PingMonConfig
{
    [JsonPropertyName("autostart")]
    public bool Autostart { get; set; } = true;

    [JsonPropertyName("interval_ms")]
    public int IntervalMs { get; set; } = 1000;

    [JsonPropertyName("timeout_ms")]
    public int TimeoutMs { get; set; } = 1000;

    [JsonPropertyName("source")]
    public string Source { get; set; } = "auto";

    [JsonPropertyName("retention_min")]
    public int RetentionMin { get; set; } = 60;

    [JsonPropertyName("stats_window_sec")]
    public int StatsWindowSec { get; set; } = 300;

    [JsonPropertyName("log_mode")]
    public string LogMode { get; set; } = "failures";

    [JsonPropertyName("log_dir")]
    public string LogDir { get; set; } = string.Empty;

    [JsonPropertyName("log_retention_days")]
    public int LogRetentionDays { get; set; } = 14;

    [JsonPropertyName("log_max_mb")]
    public int LogMaxMb { get; set; } = 200;

    [JsonPropertyName("active_preset")]
    public string ActivePreset { get; set; } = "Default";

    [JsonPropertyName("presets")]
    public List<PingPreset> Presets { get; set; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public PingMonConfig Clone() => new()
    {
        Autostart = Autostart,
        IntervalMs = IntervalMs,
        TimeoutMs = TimeoutMs,
        Source = Source,
        RetentionMin = RetentionMin,
        StatsWindowSec = StatsWindowSec,
        LogMode = LogMode,
        LogDir = LogDir,
        LogRetentionDays = LogRetentionDays,
        LogMaxMb = LogMaxMb,
        ActivePreset = ActivePreset,
        Presets = Presets.Select(p => p.Clone()).ToList(),
        ExtensionData = ExtensionData is null ? null : new Dictionary<string, JsonElement>(ExtensionData)
    };
}

public sealed class AppConfig
{
    [JsonPropertyName("listen_addr")]
    public string ListenAddr { get; set; } = "127.0.0.1:9099";

    [JsonPropertyName("primary_adapter")]
    public string PrimaryAdapter { get; set; } = "Ethernet";

    [JsonPropertyName("secondary_adapter")]
    public string SecondaryAdapter { get; set; } = "Wi-Fi";

    [JsonPropertyName("fallback_ssids")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? FallbackSsids { get; set; }

    [JsonPropertyName("probe_targets")]
    public List<string> ProbeTargets { get; set; } = [];

    [JsonPropertyName("probe_interval_ms")]
    public int ProbeIntervalMs { get; set; } = 2000;

    [JsonPropertyName("probe_timeout_ms")]
    public int ProbeTimeoutMs { get; set; } = 1500;

    [JsonPropertyName("failover_threshold")]
    public int FailoverThreshold { get; set; } = 3;

    [JsonPropertyName("recovery_threshold")]
    public int RecoveryThreshold { get; set; } = 2;

    [JsonPropertyName("primary_active_metric")]
    public int PrimaryActiveMetric { get; set; } = 10;

    [JsonPropertyName("primary_inactive_metric")]
    public int PrimaryInactiveMetric { get; set; } = 50;

    [JsonPropertyName("secondary_active_metric")]
    public int SecondaryActiveMetric { get; set; } = 15;

    [JsonPropertyName("secondary_inactive_metric")]
    public int SecondaryInactiveMetric { get; set; } = 60;

    [JsonPropertyName("auto_connect_fallback_wifi")]
    public bool AutoConnectFallbackWifi { get; set; } = true;

    [JsonPropertyName("auto_wifi_roaming")]
    public bool AutoWifiRoaming { get; set; } = true;

    [JsonPropertyName("wifi_priority_ssids")]
    public List<string> WifiPrioritySsids { get; set; } = [];

    [JsonPropertyName("wifi_failover_threshold")]
    public int WifiFailoverThreshold { get; set; } = 3;

    [JsonPropertyName("wifi_roam_cooldown_sec")]
    public int WifiRoamCooldownSec { get; set; } = 30;

    [JsonPropertyName("pingmon")]
    public PingMonConfig PingMon { get; set; } = new();

    [JsonPropertyName("failover_policy")]
    public string FailoverPolicy { get; set; } = FailoverPolicyKind.Auto;

    [JsonPropertyName("enable_windows_toast")]
    public bool EnableWindowsToast { get; set; } = true;

    [JsonPropertyName("toast_cooldown_sec")]
    public int ToastCooldownSec { get; set; } = 60;

    [JsonPropertyName("notify_on_recovery")]
    public bool NotifyOnRecovery { get; set; } = true;

    [JsonPropertyName("language")]
    public string Language { get; set; } = string.Empty;

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = LinkMode.Auto;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public AppConfig Clone() => new()
    {
        ListenAddr = ListenAddr,
        PrimaryAdapter = PrimaryAdapter,
        SecondaryAdapter = SecondaryAdapter,
        FallbackSsids = FallbackSsids is null ? null : [.. FallbackSsids],
        ProbeTargets = [.. ProbeTargets],
        ProbeIntervalMs = ProbeIntervalMs,
        ProbeTimeoutMs = ProbeTimeoutMs,
        FailoverThreshold = FailoverThreshold,
        RecoveryThreshold = RecoveryThreshold,
        PrimaryActiveMetric = PrimaryActiveMetric,
        PrimaryInactiveMetric = PrimaryInactiveMetric,
        SecondaryActiveMetric = SecondaryActiveMetric,
        SecondaryInactiveMetric = SecondaryInactiveMetric,
        AutoConnectFallbackWifi = AutoConnectFallbackWifi,
        AutoWifiRoaming = AutoWifiRoaming,
        WifiPrioritySsids = [.. WifiPrioritySsids],
        WifiFailoverThreshold = WifiFailoverThreshold,
        WifiRoamCooldownSec = WifiRoamCooldownSec,
        PingMon = PingMon.Clone(),
        FailoverPolicy = FailoverPolicy,
        EnableWindowsToast = EnableWindowsToast,
        ToastCooldownSec = ToastCooldownSec,
        NotifyOnRecovery = NotifyOnRecovery,
        Language = Language,
        Mode = Mode,
        ExtensionData = ExtensionData is null ? null : new Dictionary<string, JsonElement>(ExtensionData)
    };
}
