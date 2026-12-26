using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Widget;

public sealed record WidgetDownAlert(
    string TargetId,
    string DisplayName,
    string FullLabel,
    long DownSinceMs,
    int DownDurationSeconds,
    int TargetOrder);

public sealed record WidgetAlertSummary(
    IReadOnlyList<WidgetDownAlert> VisibleAlerts,
    int OverflowCount,
    int TotalDownCount);

public sealed class WidgetDownDetector
{
    public const int DownConsecutiveLossThreshold = 3;
    public const int MaxVisibleAlertRows = 3;

    private const int SampleStatusOk = 0;
    private const int SampleStatusBlocked = 2;

    private sealed class TargetTracker
    {
        public bool HasEverReplied;
        public int ConsecutiveLosses;
        public long? FirstLossTsMs;
        public bool IsDown;
        public long LastProcessedSampleTsMs;
        public ulong LastObservedOkTotal;
        public int LastObservedSamples;
    }

    private readonly Dictionary<string, TargetTracker> _trackers = new(StringComparer.OrdinalIgnoreCase);

    public void Reset()
    {
        _trackers.Clear();
    }

    public void ProcessPayload(
        PingMonStatus status,
        IReadOnlyDictionary<string, List<double[]>>? delta)
    {
        ArgumentNullException.ThrowIfNull(status);

        if (!status.Running || status.Targets.Count == 0)
        {
            Reset();
            return;
        }

        HashSet<string> activeIds = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < status.Targets.Count; i++)
        {
            activeIds.Add(status.Targets[i].Id);
        }

        // Remove trackers for targets that were removed from Ping Tracer.
        if (_trackers.Count > 0)
        {
            List<string>? toRemove = null;
            foreach (string key in _trackers.Keys)
            {
                if (!activeIds.Contains(key))
                {
                    toRemove ??= [];
                    toRemove.Add(key);
                }
            }

            if (toRemove is not null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                {
                    _trackers.Remove(toRemove[i]);
                }
            }
        }

        for (int i = 0; i < status.Targets.Count; i++)
        {
            PingMonTargetStatus target = status.Targets[i];
            if (!_trackers.TryGetValue(target.Id, out TargetTracker? tracker))
            {
                tracker = new TargetTracker();
                _trackers[target.Id] = tracker;
            }

            // Detect a Ping Tracer session restart for this target (counters reset).
            if (target.OkTotal < tracker.LastObservedOkTotal ||
                (target.Samples == 0 && tracker.LastObservedSamples > 0))
            {
                tracker.HasEverReplied = false;
                tracker.ConsecutiveLosses = 0;
                tracker.FirstLossTsMs = null;
                tracker.IsDown = false;
                tracker.LastProcessedSampleTsMs = 0;
            }

            tracker.LastObservedOkTotal = target.OkTotal;
            tracker.LastObservedSamples = target.Samples;

            // If Ping Tracer already saw a successful reply before the widget opened,
            // mark this host as having replied so subsequent losses can alert.
            if (target.OkTotal > 0 || target.Stats.Ok > 0)
            {
                tracker.HasEverReplied = true;
            }

            if (delta is not null &&
                TryGetDelta(delta, target.Id, out List<double[]>? samples) &&
                samples is { Count: > 0 })
            {
                for (int s = 0; s < samples.Count; s++)
                {
                    double[] triple = samples[s];
                    if (triple.Length < 3)
                    {
                        continue;
                    }

                    long tsMs = (long)triple[0];
                    if (tsMs <= tracker.LastProcessedSampleTsMs)
                    {
                        continue;
                    }

                    tracker.LastProcessedSampleTsMs = tsMs;
                    double rttMs = triple[1];
                    int statusCode = (int)triple[2];

                    ApplySample(tracker, tsMs, rttMs, statusCode);
                }
            }

            // Hosts currently marked blocked by Ping Tracer do not alert.
            if (target.Blocked)
            {
                tracker.ConsecutiveLosses = 0;
                tracker.FirstLossTsMs = null;
                tracker.IsDown = false;
            }
        }
    }

    /// <summary>
    /// True when the target is down by the widget rule (3 consecutive timeouts after at least one reply).
    /// Hosts that never replied and blocked hosts are never down. <paramref name="downSeconds"/> is the
    /// time since the first lost probe of the current run.
    /// </summary>
    public bool TryGetDown(string targetId, long nowMs, out int downSeconds)
    {
        downSeconds = 0;
        if (string.IsNullOrEmpty(targetId) ||
            !_trackers.TryGetValue(targetId, out TargetTracker? tracker) ||
            !tracker.HasEverReplied ||
            !tracker.IsDown ||
            !tracker.FirstLossTsMs.HasValue)
        {
            return false;
        }

        downSeconds = (int)Math.Max(0L, (nowMs - tracker.FirstLossTsMs.Value) / 1000L);
        return true;
    }

    public WidgetAlertSummary GetAlerts(
        IReadOnlyList<PingMonTargetStatus> targets,
        IReadOnlyCollection<string>? pinnedTargetIds,
        IReadOnlyCollection<string>? ignoredTargetIds,
        long nowMs)
    {
        ArgumentNullException.ThrowIfNull(targets);

        if (targets.Count == 0 || _trackers.Count == 0)
        {
            return new WidgetAlertSummary([], OverflowCount: 0, TotalDownCount: 0);
        }

        HashSet<string> pinnedSet = pinnedTargetIds is { Count: > 0 }
            ? new HashSet<string>(pinnedTargetIds, StringComparer.OrdinalIgnoreCase)
            : [];
        HashSet<string> ignoredSet = ignoredTargetIds is { Count: > 0 }
            ? new HashSet<string>(ignoredTargetIds, StringComparer.OrdinalIgnoreCase)
            : [];

        List<WidgetDownAlert> downAlerts = [];

        for (int i = 0; i < targets.Count; i++)
        {
            PingMonTargetStatus target = targets[i];
            if (target.Blocked || pinnedSet.Contains(target.Id) || ignoredSet.Contains(target.Id))
            {
                continue;
            }

            if (!_trackers.TryGetValue(target.Id, out TargetTracker? tracker) ||
                !tracker.HasEverReplied ||
                !tracker.IsDown ||
                !tracker.FirstLossTsMs.HasValue)
            {
                continue;
            }

            long downSinceMs = tracker.FirstLossTsMs.Value;
            int durationSec = (int)Math.Max(0L, (nowMs - downSinceMs) / 1000L);

            downAlerts.Add(new WidgetDownAlert(
                TargetId: target.Id,
                DisplayName: WidgetTargetSelection.FormatTargetHostName(target),
                FullLabel: WidgetTargetSelection.FormatTargetLabel(target),
                DownSinceMs: downSinceMs,
                DownDurationSeconds: durationSec,
                TargetOrder: i));
        }

        if (downAlerts.Count == 0)
        {
            return new WidgetAlertSummary([], OverflowCount: 0, TotalDownCount: 0);
        }

        // Longest down first (earliest DownSinceMs first), then Ping Tracer order for stability.
        downAlerts.Sort(static (a, b) =>
        {
            int byStart = a.DownSinceMs.CompareTo(b.DownSinceMs);
            return byStart != 0 ? byStart : a.TargetOrder.CompareTo(b.TargetOrder);
        });

        int total = downAlerts.Count;
        if (total <= MaxVisibleAlertRows)
        {
            return new WidgetAlertSummary(downAlerts, OverflowCount: 0, TotalDownCount: total);
        }

        List<WidgetDownAlert> visible = downAlerts.GetRange(0, MaxVisibleAlertRows);
        return new WidgetAlertSummary(visible, OverflowCount: total - MaxVisibleAlertRows, TotalDownCount: total);
    }

    private static void ApplySample(TargetTracker tracker, long tsMs, double rttMs, int statusCode)
    {
        if (statusCode == SampleStatusOk && rttMs >= 0)
        {
            tracker.HasEverReplied = true;
            tracker.ConsecutiveLosses = 0;
            tracker.FirstLossTsMs = null;
            tracker.IsDown = false;
            return;
        }

        if (statusCode == SampleStatusBlocked)
        {
            tracker.ConsecutiveLosses = 0;
            tracker.FirstLossTsMs = null;
            tracker.IsDown = false;
            return;
        }

        // Loss / timeout / error: only counts toward down once the host has replied at least once.
        if (!tracker.HasEverReplied)
        {
            return;
        }

        tracker.ConsecutiveLosses++;
        tracker.FirstLossTsMs ??= tsMs;

        if (tracker.ConsecutiveLosses >= DownConsecutiveLossThreshold)
        {
            tracker.IsDown = true;
        }
    }

    private static bool TryGetDelta(
        IReadOnlyDictionary<string, List<double[]>> delta,
        string targetId,
        out List<double[]>? samples)
    {
        if (delta.TryGetValue(targetId, out samples))
        {
            return true;
        }

        foreach (KeyValuePair<string, List<double[]>> pair in delta)
        {
            if (string.Equals(pair.Key, targetId, StringComparison.OrdinalIgnoreCase))
            {
                samples = pair.Value;
                return true;
            }
        }

        samples = null;
        return false;
    }
}
