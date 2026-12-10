namespace TsundereRoute.UI.Core.Settings;

public enum SensitivityPresetKind
{
    Relaxed,
    Balanced,
    Sensitive,
    Custom
}

public sealed record SensitivityValues(
    int ProbeIntervalMs,
    int ProbeTimeoutMs,
    int FailoverThreshold,
    int RecoveryThreshold,
    int WifiFailoverThreshold);

/// <summary>
/// Maps user-facing failover sensitivity presets to the underlying probe/threshold parameters.
/// </summary>
public static class SensitivityPresets
{
    /// <summary>
    /// Relaxed: prioritizes link stability over switch speed.
    /// Probes every 5s with a generous 2.5s timeout and requires 5 consecutive failures (~25s)
    /// before failing over, plus 3 consecutive successes (~15s) before recovering.
    /// Useful on congested or high-jitter connections where brief blips should not trigger a switch.
    /// </summary>
    public static readonly SensitivityValues Relaxed = new(
        ProbeIntervalMs: 5000,
        ProbeTimeoutMs: 2500,
        FailoverThreshold: 5,
        RecoveryThreshold: 3,
        WifiFailoverThreshold: 5);

    /// <summary>
    /// Balanced: matches config.DefaultConfig() in internal/config/config.go.
    /// Probes every 2s with a 1.5s timeout; fails over after 3 failures (~6s) and recovers after 2 successes (~4s).
    /// </summary>
    public static readonly SensitivityValues Balanced = new(
        ProbeIntervalMs: 2000,
        ProbeTimeoutMs: 1500,
        FailoverThreshold: 3,
        RecoveryThreshold: 2,
        WifiFailoverThreshold: 3);

    /// <summary>
    /// Sensitive: reacts quickly for latency-sensitive workloads (calls, gaming).
    /// Probes every 1s with a 1s timeout; fails over after 2 failures (~2s) and requires 3 successes (~3s)
    /// before switching back to prevent flapping.
    /// </summary>
    public static readonly SensitivityValues Sensitive = new(
        ProbeIntervalMs: 1000,
        ProbeTimeoutMs: 1000,
        FailoverThreshold: 2,
        RecoveryThreshold: 3,
        WifiFailoverThreshold: 2);

    public static SensitivityValues? GetValues(SensitivityPresetKind preset) => preset switch
    {
        SensitivityPresetKind.Relaxed => Relaxed,
        SensitivityPresetKind.Balanced => Balanced,
        SensitivityPresetKind.Sensitive => Sensitive,
        _ => null
    };

    public static SensitivityPresetKind Detect(
        int probeIntervalMs,
        int probeTimeoutMs,
        int failoverThreshold,
        int recoveryThreshold,
        int wifiFailoverThreshold)
    {
        SensitivityValues current = new(
            probeIntervalMs,
            probeTimeoutMs,
            failoverThreshold,
            recoveryThreshold,
            wifiFailoverThreshold);

        if (current == Relaxed)
        {
            return SensitivityPresetKind.Relaxed;
        }

        if (current == Balanced)
        {
            return SensitivityPresetKind.Balanced;
        }

        if (current == Sensitive)
        {
            return SensitivityPresetKind.Sensitive;
        }

        return SensitivityPresetKind.Custom;
    }
}
