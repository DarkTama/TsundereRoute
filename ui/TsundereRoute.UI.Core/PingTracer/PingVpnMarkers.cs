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
