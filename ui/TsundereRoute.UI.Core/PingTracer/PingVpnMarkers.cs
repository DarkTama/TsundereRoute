using System.Globalization;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.PingTracer;

public enum PingVpnMarkerKind
{
    Connected,
    Disconnected,
    Switched
}

public sealed record PingVpnMarker(
    long TimestampMs,
    string FromVpn,
    string ToVpn,
    PingVpnMarkerKind Kind);

public sealed record PingVpnSpan(
    long StartMs,
    long EndMs,
    string Vpn);

public sealed record PingVpnCluster(
    IReadOnlyList<PingVpnMarker> Items,
    long TimestampMs,
    PingVpnMarkerKind VisualKind);

public sealed record PingVpnLabelPlacement(
    int ClusterIndex,
    string Text,
    double Left,
    int Row,
    double Width);

public static class PingVpnMarkers
{
    /// <summary>
    /// Collapses redundant or transient VPN transitions (reverting within 2 sample intervals)
    /// into clean debounced state checkpoints.
    /// </summary>
    public static IReadOnlyList<PingVpnChange> DebounceChanges(
        IReadOnlyList<PingVpnChange> changes,
        long intervalMs)
    {
        if (changes.Count == 0)
        {
            return [];
        }

        List<PingVpnChange> ordered = changes
            .OrderBy(c => c.TimestampMs)
            .Select(c => new PingVpnChange(c.TimestampMs, (c.Vpn ?? string.Empty).Trim()))
            .ToList();

        // Collapse immediate duplicates before debouncing blips.
        List<PingVpnChange> deduped = new(ordered.Count) { ordered[0] };
        for (int i = 1; i < ordered.Count; i++)
        {
            if (string.Equals(ordered[i].Vpn, deduped[^1].Vpn, StringComparison.Ordinal))
            {
                continue;
            }
            deduped.Add(ordered[i]);
        }

        long maxBlipMs = 2L * Math.Max(1L, intervalMs);
        List<PingVpnChange> clean = new(deduped.Count) { deduped[0] };

        for (int i = 1; i < deduped.Count; i++)
        {
            PingVpnChange current = deduped[i];
            if (string.Equals(current.Vpn, clean[^1].Vpn, StringComparison.Ordinal))
            {
                continue;
            }

            if (i + 1 < deduped.Count)
            {
                PingVpnChange next = deduped[i + 1];
                long durationMs = next.TimestampMs - current.TimestampMs;
                if (durationMs <= maxBlipMs && string.Equals(next.Vpn, clean[^1].Vpn, StringComparison.Ordinal))
                {
                    // Skip the transient state change and its quick revert.
                    i++;
                    continue;
                }
            }

            clean.Add(current);
        }

        return clean;
    }

    public static IReadOnlyList<PingVpnMarker> ComputeMarkers(
        IReadOnlyList<PingVpnChange> changes,
        long intervalMs,
        long sinceMs = long.MinValue,
        long endMs = long.MaxValue)
    {
        IReadOnlyList<PingVpnChange> clean = DebounceChanges(changes, intervalMs);
        if (clean.Count < 2)
        {
            return [];
        }

        List<PingVpnMarker> markers = new(clean.Count - 1);
        for (int i = 1; i < clean.Count; i++)
        {
            PingVpnChange prev = clean[i - 1];
            PingVpnChange next = clean[i];
            if (next.TimestampMs < sinceMs || next.TimestampMs > endMs)
            {
                continue;
            }

            PingVpnMarkerKind kind = (string.IsNullOrEmpty(prev.Vpn), string.IsNullOrEmpty(next.Vpn)) switch
            {
                (true, false) => PingVpnMarkerKind.Connected,
                (false, true) => PingVpnMarkerKind.Disconnected,
                _ => PingVpnMarkerKind.Switched
            };

            markers.Add(new PingVpnMarker(next.TimestampMs, prev.Vpn, next.Vpn, kind));
        }

        return markers;
    }

    public static IReadOnlyList<PingVpnSpan> ComputeSpans(
        IReadOnlyList<PingVpnChange> changes,
        long intervalMs,
        long sinceMs,
        long endMs)
    {
        if (endMs <= sinceMs)
        {
            return [];
        }

        IReadOnlyList<PingVpnChange> clean = DebounceChanges(changes, intervalMs);
        if (clean.Count == 0)
        {
            return [];
        }

        List<PingVpnSpan> spans = [];
        for (int i = 0; i < clean.Count; i++)
        {
            string vpn = clean[i].Vpn;
            if (string.IsNullOrEmpty(vpn))
            {
                continue;
            }

            long segStart = Math.Max(sinceMs, clean[i].TimestampMs);
            long segEnd = i + 1 < clean.Count ? Math.Min(endMs, clean[i + 1].TimestampMs) : endMs;
            if (segEnd > segStart)
            {
                spans.Add(new PingVpnSpan(segStart, segEnd, vpn));
            }
        }

        return spans;
    }

    public static string FormatMarkerLabel(PingVpnMarker marker, ILocalizer localizer) =>
        marker.Kind switch
        {
            PingVpnMarkerKind.Connected => string.Format(CultureInfo.CurrentCulture, localizer["PingTracer.Chart.VpnOn"], marker.ToVpn),
            PingVpnMarkerKind.Disconnected => localizer["PingTracer.Chart.VpnOff"],
            PingVpnMarkerKind.Switched => string.Format(CultureInfo.CurrentCulture, localizer["PingTracer.Chart.VpnSwitch"], marker.FromVpn, marker.ToVpn),
            _ => marker.ToVpn
        };

    public static string FormatClusterLabel(PingVpnCluster cluster, ILocalizer localizer)
    {
        if (cluster.Items.Count == 1)
        {
            return FormatMarkerLabel(cluster.Items[0], localizer);
        }

        string lastVpn = cluster.Items[^1].ToVpn;
        string finalState = string.IsNullOrEmpty(lastVpn)
            ? localizer["PingTracer.Chart.VpnStateOff"]
            : lastVpn;
        return string.Format(CultureInfo.CurrentCulture, localizer["PingTracer.Chart.VpnCluster"], cluster.Items.Count, finalState);
    }

    public static string FormatEventDescription(PingVpnMarker marker, ILocalizer localizer) =>
        marker.Kind switch
        {
            PingVpnMarkerKind.Connected => string.Format(CultureInfo.CurrentCulture, localizer["PingTracer.VpnEvents.Connected"], marker.ToVpn),
            PingVpnMarkerKind.Disconnected => localizer["PingTracer.VpnEvents.Disconnected"],
            PingVpnMarkerKind.Switched => string.Format(CultureInfo.CurrentCulture, localizer["PingTracer.VpnEvents.Switched"], marker.FromVpn, marker.ToVpn),
            _ => marker.ToVpn
        };

    public static IReadOnlyList<string> FormatClusterTooltipLines(
        PingVpnCluster cluster,
        ILocalizer localizer,
        CultureInfo culture,
        TimeZoneInfo? timeZone = null)
    {
        List<string> lines = new(cluster.Items.Count);
        foreach (PingVpnMarker item in cluster.Items)
        {
            string clock = PingTimeAxis.FormatClock(item.TimestampMs, culture, timeZone);
            lines.Add($"{clock} \u00B7 {FormatEventDescription(item, localizer)}");
        }
        return lines;
    }

    public static IReadOnlyList<PingVpnCluster> ClusterMarkers(
        IReadOnlyList<PingVpnMarker> markers,
        long startMs,
        long endMs,
        double plotWidth,
        double minGapPx = 90.0)
    {
        if (markers.Count == 0 || plotWidth <= 0.0)
        {
            return [];
        }

        long windowMs = Math.Max(1000L, endMs - startMs);
        double MapX(long ms) => Math.Clamp((double)(ms - startMs) / windowMs, 0.0, 1.0) * plotWidth;

        List<PingVpnMarker> visible = markers
            .Where(m => m.TimestampMs >= startMs && m.TimestampMs <= endMs)
            .OrderBy(m => m.TimestampMs)
            .ToList();

        if (visible.Count == 0)
        {
            return [];
        }

        List<PingVpnCluster> clusters = [];
        List<PingVpnMarker> current = [visible[0]];
        double lastX = MapX(visible[0].TimestampMs);

        for (int i = 1; i < visible.Count; i++)
        {
            double x = MapX(visible[i].TimestampMs);
            if (x - lastX < minGapPx)
            {
                current.Add(visible[i]);
                lastX = x;
                continue;
            }

            clusters.Add(BuildCluster(current));
            current = [visible[i]];
            lastX = x;
        }

        clusters.Add(BuildCluster(current));
        return clusters;
    }

    private static PingVpnCluster BuildCluster(List<PingVpnMarker> items)
    {
        PingVpnMarkerKind kind = items.Count == 1
            ? items[0].Kind
            : string.IsNullOrEmpty(items[^1].ToVpn)
                ? PingVpnMarkerKind.Disconnected
                : PingVpnMarkerKind.Connected;
        return new PingVpnCluster(items.ToArray(), items[0].TimestampMs, kind);
    }

    public static string TruncateWithEllipsis(
        string text,
        Func<string, double> measureWidth,
        double maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0.0)
        {
            return string.Empty;
        }

        if (measureWidth(text) <= maxWidth)
        {
            return text;
        }

        const string ellipsis = "\u2026";
        if (measureWidth(ellipsis) > maxWidth)
        {
            return string.Empty;
        }

        int lo = 0;
        int hi = text.Length - 1;
        string best = ellipsis;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            string candidate = text[..mid].TrimEnd() + ellipsis;
            if (measureWidth(candidate) <= maxWidth)
            {
                best = candidate;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return best;
    }

    /// <summary>
    /// Places cluster labels left-to-right across up to 2 rows without horizontal overlap,
    /// shifting left near the right plot edge or truncating with an ellipsis if needed.
    /// </summary>
    public static IReadOnlyList<PingVpnLabelPlacement> LayoutLabels(
        IReadOnlyList<PingVpnCluster> clusters,
        long startMs,
        long endMs,
        double plotWidth,
        Func<PingVpnCluster, string> formatLabel,
        Func<string, double> measureWidth,
        double horizontalGap = 6.0,
        double margin = 4.0)
    {
        if (clusters.Count == 0 || plotWidth <= margin * 2.0)
        {
            return [];
        }

        long windowMs = Math.Max(1000L, endMs - startMs);
        double maxRight = plotWidth - margin;
        double[] rowRight = { margin - horizontalGap, margin - horizontalGap };
        List<PingVpnLabelPlacement> placements = new(clusters.Count);

        for (int i = 0; i < clusters.Count; i++)
        {
            string fullText = formatLabel(clusters[i]);
            if (string.IsNullOrWhiteSpace(fullText))
            {
                continue;
            }

            double x = Math.Clamp((double)(clusters[i].TimestampMs - startMs) / windowMs, 0.0, 1.0) * plotWidth;
            double desiredLeft = Math.Clamp(x + 4.0, margin, maxRight);
            double fullWidth = measureWidth(fullText);

            double minLeft0 = Math.Max(margin, rowRight[0] + horizontalGap);
            double minLeft1 = Math.Max(margin, rowRight[1] + horizontalGap);

            int row;
            double minLeftForRow;
            if (desiredLeft >= minLeft0)
            {
                row = 0;
                minLeftForRow = minLeft0;
            }
            else if (desiredLeft >= minLeft1)
            {
                row = 1;
                minLeftForRow = minLeft1;
            }
            else if (minLeft0 <= minLeft1)
            {
                row = 0;
                minLeftForRow = minLeft0;
            }
            else
            {
                row = 1;
                minLeftForRow = minLeft1;
            }

            if (minLeftForRow >= maxRight)
            {
                continue;
            }

            double left = Math.Max(desiredLeft, minLeftForRow);
            // If near the right edge and space remains to the left on this row, pull left so the label stays readable.
            if (left + fullWidth > maxRight && minLeftForRow < left)
            {
                left = Math.Max(minLeftForRow, maxRight - fullWidth);
            }

            double availableWidth = maxRight - left;
            string fitted = TruncateWithEllipsis(fullText, measureWidth, availableWidth);
            if (string.IsNullOrEmpty(fitted))
            {
                continue;
            }

            double fittedWidth = measureWidth(fitted);
            rowRight[row] = left + fittedWidth;
            placements.Add(new PingVpnLabelPlacement(i, fitted, left, row, fittedWidth));
        }

        return placements;
    }
}

/// <summary>Maintains chronological VPN transitions across initial history loads and SSE deltas.</summary>
public sealed class PingVpnTransitionBuffer
{
    private readonly List<PingVpnChange> _changes = [];

    public void MergeHistory(IReadOnlyList<PingVpnChange> changes, long trimCutoffMs)
    {
        MergeNormalized(changes);
        TrimOlderThan(trimCutoffMs);
    }

    public void AppendChanges(IReadOnlyList<PingVpnChange> changes, long trimCutoffMs)
    {
        if (changes.Count == 0)
        {
            TrimOlderThan(trimCutoffMs);
            return;
        }

        MergeNormalized(changes);
        TrimOlderThan(trimCutoffMs);
    }

    public void TrimOlderThan(long minTimestampMs)
    {
        if (_changes.Count == 0)
        {
            return;
        }

        int lastBeforeOrAtCutoff = -1;
        for (int i = 0; i < _changes.Count; i++)
        {
            if (_changes[i].TimestampMs <= minTimestampMs)
            {
                lastBeforeOrAtCutoff = i;
            }
            else
            {
                break;
            }
        }

        if (lastBeforeOrAtCutoff > 0)
        {
            _changes.RemoveRange(0, lastBeforeOrAtCutoff);
        }
    }

    public IReadOnlyList<PingVpnChange> GetChanges() => _changes.ToArray();

    public void Clear() => _changes.Clear();

    private void MergeNormalized(IReadOnlyList<PingVpnChange> incoming)
    {
        if (incoming.Count == 0)
        {
            return;
        }

        Dictionary<long, string> byTimestamp = new();
        foreach (PingVpnChange existing in _changes)
        {
            byTimestamp[existing.TimestampMs] = existing.Vpn;
        }
        foreach (PingVpnChange item in incoming)
        {
            byTimestamp[item.TimestampMs] = (item.Vpn ?? string.Empty).Trim();
        }

        _changes.Clear();
        foreach ((long ts, string vpn) in byTimestamp.OrderBy(kv => kv.Key))
        {
            _changes.Add(new PingVpnChange(ts, vpn));
        }
    }
}
