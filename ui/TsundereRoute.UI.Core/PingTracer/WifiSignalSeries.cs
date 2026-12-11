using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.PingTracer;

public enum WifiSignalQuality
{
    Normal,
    Warning,
    Critical
}

public readonly record struct WifiSignalPoint(long TimestampMs, double SignalPercent);

public readonly record struct WifiSignalLanePoint(
    double X,
    double Y,
    double SignalPercent,
    WifiSignalQuality Quality);

public sealed record WifiSignalAreaSpan(
    WifiSignalQuality Quality,
    IReadOnlyList<WifiSignalLanePoint> Points);

public static class WifiSignalSeries
{
    public const double NormalThresholdPercent = 60.0;
    public const double WarningThresholdPercent = 40.0;

    public static WifiSignalQuality ClassifyQuality(double signalPercent)
    {
        if (double.IsNaN(signalPercent) || double.IsInfinity(signalPercent))
        {
            return WifiSignalQuality.Critical;
        }

        double clamped = Math.Clamp(signalPercent, 0.0, 100.0);
        if (clamped >= NormalThresholdPercent)
        {
            return WifiSignalQuality.Normal;
        }

        if (clamped >= WarningThresholdPercent)
        {
            return WifiSignalQuality.Warning;
        }

        return WifiSignalQuality.Critical;
    }

    public static double MapHeight(double signalPercent, double laneHeight)
    {
        if (laneHeight <= 0.0 || double.IsNaN(signalPercent) || double.IsInfinity(signalPercent))
        {
            return 0.0;
        }

        double clamped = Math.Clamp(signalPercent, 0.0, 100.0);
        return clamped / 100.0 * laneHeight;
    }

    public static double MapY(double signalPercent, double verticalPadding, double plotHeight)
    {
        double safeHeight = Math.Max(1.0, plotHeight);
        return verticalPadding + safeHeight - MapHeight(signalPercent, safeHeight);
    }

    public static IReadOnlyList<WifiSignalAreaSpan> BuildLaneSpans(
        IReadOnlyList<WifiSignalPoint> segment,
        long startMs,
        long windowMs,
        double width,
        double laneHeight,
        double topPadding = 2.0)
    {
        ArgumentNullException.ThrowIfNull(segment);

        if (segment.Count == 0 || width <= 0.0 || laneHeight <= 0.0 || windowMs <= 0L)
        {
            return [];
        }

        double safeTopPadding = Math.Clamp(topPadding, 0.0, Math.Max(0.0, laneHeight - 1.0));
        double plotHeight = Math.Max(1.0, laneHeight - safeTopPadding);

        WifiSignalLanePoint ToLanePoint(WifiSignalPoint pt)
        {
            double x = Math.Clamp((double)(pt.TimestampMs - startMs) / windowMs, 0.0, 1.0) * width;
            double clamped = Math.Clamp(pt.SignalPercent, 0.0, 100.0);
            double y = MapY(clamped, safeTopPadding, plotHeight);
            return new WifiSignalLanePoint(x, y, clamped, ClassifyQuality(clamped));
        }

        if (segment.Count == 1)
        {
            WifiSignalLanePoint only = ToLanePoint(segment[0]);
            double x0 = Math.Max(0.0, only.X - 1.5);
            double x1 = Math.Min(width, only.X + 1.5);
            return
            [
                new WifiSignalAreaSpan(only.Quality, [only with { X = x0 }, only with { X = x1 }])
            ];
        }

        List<WifiSignalAreaSpan> spans = [];
        WifiSignalLanePoint first = ToLanePoint(segment[0]);
        WifiSignalQuality currentQuality = first.Quality;
        List<WifiSignalLanePoint> currentPoints = [first];

        for (int i = 1; i < segment.Count; i++)
        {
            WifiSignalLanePoint next = ToLanePoint(segment[i]);
            if (next.Quality == currentQuality)
            {
                currentPoints.Add(next);
                continue;
            }

            WifiSignalLanePoint prev = currentPoints[^1];
            double midX = (prev.X + next.X) * 0.5;
            double midY = (prev.Y + next.Y) * 0.5;
            double midPct = (prev.SignalPercent + next.SignalPercent) * 0.5;

            currentPoints.Add(new WifiSignalLanePoint(midX, midY, midPct, currentQuality));
            spans.Add(new WifiSignalAreaSpan(currentQuality, currentPoints));

            currentQuality = next.Quality;
            currentPoints =
            [
                new WifiSignalLanePoint(midX, midY, midPct, currentQuality),
                next
            ];
        }

        spans.Add(new WifiSignalAreaSpan(currentQuality, currentPoints));
        return spans;
    }

    public static IReadOnlyList<IReadOnlyList<WifiSignalPoint>> ExtractSegments(
        IEnumerable<IReadOnlyList<PingSamplePoint>> targetSeries,
        long startMs,
        long endMs,
        long intervalMs)
    {
        ArgumentNullException.ThrowIfNull(targetSeries);
        if (endMs < startMs)
        {
            return [];
        }

        List<(long TimestampMs, double? SignalPercent)> raw = [];
        foreach (IReadOnlyList<PingSamplePoint> series in targetSeries)
        {
            for (int i = 0; i < series.Count; i++)
            {
                PingSamplePoint sample = series[i];
                if (sample.TimestampMs >= startMs && sample.TimestampMs <= endMs)
                {
                    raw.Add((sample.TimestampMs, sample.WifiSignalPercent));
                }
            }
        }

        if (raw.Count == 0)
        {
            return [];
        }

        raw.Sort((a, b) => a.TimestampMs.CompareTo(b.TimestampMs));

        long safeIntervalMs = Math.Max(200L, intervalMs);
        long bucketMs = Math.Clamp(safeIntervalMs / 2L, 150L, 500L);
        long maxGapMs = Math.Max(safeIntervalMs * 3L, 5000L);

        List<List<WifiSignalPoint>> segments = [];
        List<WifiSignalPoint>? current = null;

        int idx = 0;
        while (idx < raw.Count)
        {
            long bucketStart = raw[idx].TimestampMs;
            double? bucketSignal = raw[idx].SignalPercent;
            idx++;

            while (idx < raw.Count && raw[idx].TimestampMs - bucketStart <= bucketMs)
            {
                if (raw[idx].SignalPercent.HasValue)
                {
                    bucketSignal = raw[idx].SignalPercent;
                }
                idx++;
            }

            if (!bucketSignal.HasValue)
            {
                if (current is { Count: > 0 })
                {
                    segments.Add(current);
                    current = null;
                }
                continue;
            }

            double clamped = Math.Clamp(bucketSignal.Value, 0.0, 100.0);
            if (current is { Count: > 0 } && bucketStart - current[^1].TimestampMs > maxGapMs)
            {
                segments.Add(current);
                current = null;
            }

            current ??= [];
            current.Add(new WifiSignalPoint(bucketStart, clamped));
        }

        if (current is { Count: > 0 })
        {
            segments.Add(current);
        }

        return segments;
    }

    public static double? LatestValue(IReadOnlyList<IReadOnlyList<WifiSignalPoint>> segments)
    {
        for (int i = segments.Count - 1; i >= 0; i--)
        {
            IReadOnlyList<WifiSignalPoint> seg = segments[i];
            if (seg.Count > 0)
            {
                return seg[^1].SignalPercent;
            }
        }

        return null;
    }

    public static WifiSignalPoint? FindNearestPoint(
        IReadOnlyList<IReadOnlyList<WifiSignalPoint>> segments,
        long targetMs,
        long maxDistanceMs)
    {
        if (segments.Count == 0 || maxDistanceMs < 0)
        {
            return null;
        }

        WifiSignalPoint? best = null;
        long bestDiff = long.MaxValue;

        for (int s = 0; s < segments.Count; s++)
        {
            IReadOnlyList<WifiSignalPoint> seg = segments[s];
            for (int i = 0; i < seg.Count; i++)
            {
                long diff = Math.Abs(seg[i].TimestampMs - targetMs);
                if (diff <= maxDistanceMs && diff < bestDiff)
                {
                    bestDiff = diff;
                    best = seg[i];
                }
            }
        }

        return best;
    }

    public static bool IsTrafficOnWifi(SummarySnapshot? summary) =>
        summary is not null &&
        (string.Equals(summary.ActiveLink, ActiveLinkKind.Secondary, StringComparison.OrdinalIgnoreCase) ||
         (summary.WifiOnly && !string.Equals(summary.ActiveLink, ActiveLinkKind.None, StringComparison.OrdinalIgnoreCase)));

    public static bool ShouldRenderWifiLane(
        bool hasWifiData,
        bool userShowWifiSignal,
        ActiveLinkTimeline? linkTimeline,
        long startMs,
        long endMs,
        SummarySnapshot? currentSummary)
    {
        if (!hasWifiData)
        {
            return false;
        }

        bool wifiInWindow = linkTimeline is not null
            ? linkTimeline.WasSecondaryActiveInWindow(startMs, endMs, currentSummary?.ActiveLink)
            : IsTrafficOnWifi(currentSummary);

        return wifiInWindow && userShowWifiSignal;
    }
}

/// <summary>
/// Tracks active-link transitions across time so Ping Tracer knows whether Wi-Fi carried traffic
/// anywhere inside a chart window even after failing back to Ethernet.
/// </summary>
public sealed class ActiveLinkTimeline
{
    private readonly List<(long TimestampMs, string Link)> _events = [];
    private readonly object _gate = new();

    public void Record(long timestampMs, string? link, long trimCutoffMs = 0)
    {
        string normalized = string.IsNullOrWhiteSpace(link) ? ActiveLinkKind.None : link.Trim();
        lock (_gate)
        {
            if (_events.Count > 0 && string.Equals(_events[^1].Link, normalized, StringComparison.OrdinalIgnoreCase))
            {
                TrimLocked(trimCutoffMs);
                return;
            }

            if (_events.Count > 0 && timestampMs < _events[^1].TimestampMs)
            {
                timestampMs = _events[^1].TimestampMs;
            }

            _events.Add((timestampMs, normalized));
            TrimLocked(trimCutoffMs);
        }
    }

    public bool WasSecondaryActiveInWindow(long startMs, long endMs, string? fallbackCurrent = null)
    {
        if (endMs < startMs)
        {
            return false;
        }

        lock (_gate)
        {
            if (_events.Count == 0)
            {
                return string.Equals(fallbackCurrent, ActiveLinkKind.Secondary, StringComparison.OrdinalIgnoreCase);
            }

            string stateAtStart = ActiveLinkKind.None;
            bool hasBeforeStart = false;
            for (int i = 0; i < _events.Count; i++)
            {
                if (_events[i].TimestampMs <= startMs)
                {
                    stateAtStart = _events[i].Link;
                    hasBeforeStart = true;
                }
                else
                {
                    break;
                }
            }

            if (hasBeforeStart && string.Equals(stateAtStart, ActiveLinkKind.Secondary, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            for (int i = 0; i < _events.Count; i++)
            {
                long t = _events[i].TimestampMs;
                if (t > startMs && t <= endMs &&
                    string.Equals(_events[i].Link, ActiveLinkKind.Secondary, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private void TrimLocked(long cutoffMs)
    {
        if (cutoffMs <= 0 || _events.Count <= 1)
        {
            return;
        }

        int lastBeforeOrAt = -1;
        for (int i = 0; i < _events.Count; i++)
        {
            if (_events[i].TimestampMs <= cutoffMs)
            {
                lastBeforeOrAt = i;
            }
            else
            {
                break;
            }
        }

        if (lastBeforeOrAt > 0)
        {
            _events.RemoveRange(0, lastBeforeOrAt);
        }
    }
}
