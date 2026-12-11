namespace TsundereRoute.UI.Core.PingTracer;

public static class PingSampleStatus
{
    public const int Ok = 0;
    public const int Timeout = 1;
    public const int Blocked = 2;
    public const int Error = 3;
}

public readonly record struct PingSamplePoint(
    long TimestampMs,
    double LatencyMs,
    int StatusCode,
    double? WifiSignalPercent = null)
{
    public bool IsSuccess => StatusCode == PingSampleStatus.Ok && LatencyMs >= 0;

    public static PingSamplePoint? FromWire(double[]? tuple)
    {
        if (tuple is null || tuple.Length < 3)
        {
            return null;
        }

        long timestampMs = (long)tuple[0];
        double latencyMs = tuple[1];
        int statusCode = (int)tuple[2];
        double? wifiSignalPercent = tuple.Length >= 4 && !double.IsNaN(tuple[3]) && !double.IsInfinity(tuple[3])
            ? Math.Clamp(tuple[3], 0.0, 100.0)
            : null;
        return new PingSamplePoint(timestampMs, latencyMs, statusCode, wifiSignalPercent);
    }
}
