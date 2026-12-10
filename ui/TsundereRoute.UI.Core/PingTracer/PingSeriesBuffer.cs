namespace TsundereRoute.UI.Core.PingTracer;

public sealed class PingSeriesBuffer
{
    public const long MaxRetentionMs = 15L * 60L * 1000L;

    private readonly Dictionary<string, List<PingSamplePoint>> _series = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> TargetIds => _series.Keys;

    public bool HasTarget(string targetId) => _series.ContainsKey(targetId);

    public void ReplaceHistory(string targetId, IEnumerable<double[]>? rawSamples, long? cutoffMs = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);

        List<PingSamplePoint> list = new();
        if (rawSamples is not null)
        {
            foreach (double[] tuple in rawSamples)
            {
                PingSamplePoint? point = PingSamplePoint.FromWire(tuple);
                if (point.HasValue && (!cutoffMs.HasValue || point.Value.TimestampMs >= cutoffMs.Value))
                {
                    list.Add(point.Value);
                }
            }
        }

        list.Sort((a, b) => a.TimestampMs.CompareTo(b.TimestampMs));
        _series[targetId] = list;
    }

    public void AppendDelta(string targetId, IEnumerable<double[]>? rawSamples, long? cutoffMs = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);

        if (!_series.TryGetValue(targetId, out List<PingSamplePoint>? list))
        {
            list = new List<PingSamplePoint>();
            _series[targetId] = list;
        }

        if (rawSamples is not null)
        {
            long lastTs = list.Count > 0 ? list[^1].TimestampMs : long.MinValue;
            foreach (double[] tuple in rawSamples)
            {
                PingSamplePoint? point = PingSamplePoint.FromWire(tuple);
                if (!point.HasValue)
                {
                    continue;
                }

                if (point.Value.TimestampMs > lastTs)
                {
                    list.Add(point.Value);
                    lastTs = point.Value.TimestampMs;
                }
            }
        }

        if (cutoffMs.HasValue)
        {
            TrimList(list, cutoffMs.Value);
        }
    }

    public void TrimOlderThan(long cutoffMs)
    {
        foreach (List<PingSamplePoint> list in _series.Values)
        {
            TrimList(list, cutoffMs);
        }
    }

    public IReadOnlyList<PingSamplePoint> GetSamples(string targetId, long? sinceMs = null)
    {
        if (!_series.TryGetValue(targetId, out List<PingSamplePoint>? list) || list.Count == 0)
        {
            return [];
        }

        if (!sinceMs.HasValue)
        {
            return list;
        }

        int startIndex = LowerBound(list, sinceMs.Value);
        if (startIndex >= list.Count)
        {
            return [];
        }

        if (startIndex == 0)
        {
            return list;
        }

        return list.GetRange(startIndex, list.Count - startIndex);
    }

    public void RemoveMissingTargets(ISet<string> activeTargetIds)
    {
        List<string>? toRemove = null;
        foreach (string key in _series.Keys)
        {
            if (!activeTargetIds.Contains(key))
            {
                toRemove ??= new List<string>();
                toRemove.Add(key);
            }
        }

        if (toRemove is null)
        {
            return;
        }

        foreach (string key in toRemove)
        {
            _series.Remove(key);
        }
    }

    public void Clear() => _series.Clear();

    private static void TrimList(List<PingSamplePoint> list, long cutoffMs)
    {
        int removeCount = LowerBound(list, cutoffMs);
        if (removeCount > 0)
        {
            list.RemoveRange(0, removeCount);
        }
    }

    private static int LowerBound(List<PingSamplePoint> list, long targetTs)
    {
        int lo = 0;
        int hi = list.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (list[mid].TimestampMs < targetTs)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }
}
