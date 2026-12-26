namespace TsundereRoute.UI.Core.Widget;

/// <summary>
/// Fixed-capacity chronological ring buffer of latency samples in milliseconds.
/// Null values represent missed/timeout samples or gaps.
/// </summary>
public sealed class LatencyRingBuffer
{
    public const int DefaultCapacity = 60;

    private readonly double?[] _buffer;
    private readonly long[] _timestamps;
    private int _head;
    private int _count;

    public LatencyRingBuffer(int capacity = DefaultCapacity)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be at least 1.");
        }

        _buffer = new double?[capacity];
        _timestamps = new long[capacity];
    }

    public int Capacity => _buffer.Length;

    public int Count => _count;

    public bool IsEmpty => _count == 0;

    /// <summary>Adds a sample; <paramref name="timestampUnixMs"/> (0 when unknown) feeds the hover tooltip.</summary>
    public void Push(double? latencyMs, long timestampUnixMs = 0)
    {
        double? normalized = Normalize(latencyMs);
        _buffer[_head] = normalized;
        _timestamps[_head] = timestampUnixMs;
        _head = (_head + 1) % _buffer.Length;
        if (_count < _buffer.Length)
        {
            _count++;
        }
    }

    public void Clear()
    {
        Array.Clear(_buffer);
        Array.Clear(_timestamps);
        _head = 0;
        _count = 0;
    }

    public double? this[int index]
    {
        get
        {
            if (index < 0 || index >= _count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            int start = (_head - _count + _buffer.Length) % _buffer.Length;
            return _buffer[(start + index) % _buffer.Length];
        }
    }

    /// <summary>Unix ms timestamp of the sample at <paramref name="index"/> (oldest first); 0 when unknown.</summary>
    public long GetTimestamp(int index)
    {
        if (index < 0 || index >= _count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        int start = (_head - _count + _buffer.Length) % _buffer.Length;
        return _timestamps[(start + index) % _buffer.Length];
    }

    public IReadOnlyList<double?> Snapshot()
    {
        if (_count == 0)
        {
            return [];
        }

        double?[] result = new double?[_count];
        int start = (_head - _count + _buffer.Length) % _buffer.Length;
        for (int i = 0; i < _count; i++)
        {
            result[i] = _buffer[(start + i) % _buffer.Length];
        }

        return result;
    }

    public double? LatestValid
    {
        get
        {
            for (int i = _count - 1; i >= 0; i--)
            {
                double? sample = this[i];
                if (sample.HasValue)
                {
                    return sample.Value;
                }
            }

            return null;
        }
    }

    private static double? Normalize(double? value)
    {
        if (!value.HasValue)
        {
            return null;
        }

        double v = value.Value;
        if (double.IsNaN(v) || double.IsInfinity(v) || v < 0)
        {
            return null;
        }

        return v;
    }
}
