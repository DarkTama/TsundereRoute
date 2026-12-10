namespace TsundereRoute.UI.Core.Services;

public static class ReconnectBackoff
{
    public static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Computes exponential reconnect backoff in seconds: 1, 2, 4, 8, 15, 15, ...
    /// </summary>
    public static TimeSpan GetDelay(int attempt)
    {
        if (attempt <= 0)
        {
            return InitialDelay;
        }

        if (attempt >= 4)
        {
            return MaxDelay;
        }

        double seconds = Math.Pow(2, attempt);
        return TimeSpan.FromSeconds(Math.Min(seconds, MaxDelay.TotalSeconds));
    }
}
