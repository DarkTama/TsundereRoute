using System.Globalization;

namespace TsundereRoute.UI.Core.PingTracer;

/// <summary>Sample index range to highlight, including the neighbours that lead into it.</summary>
public readonly record struct PingSampleRange(int FirstIndex, int LastIndex);

public static class PingHighLatency
{
    public static IReadOnlyList<PingSampleRange> FindRanges(IReadOnlyList<PingSamplePoint> samples, double limitMs)
    {
        List<PingSampleRange> ranges = new();
        int i = 0;
        while (i < samples.Count)
        {
            if (!IsAbove(samples[i], limitMs))
            {
                i++;
                continue;
            }

            int last = i;
            while (last + 1 < samples.Count && IsAbove(samples[last + 1], limitMs))
            {
                last++;
            }

            int from = i > 0 && samples[i - 1].IsSuccess ? i - 1 : i;
            int to = last + 1 < samples.Count && samples[last + 1].IsSuccess ? last + 1 : last;
            ranges.Add(new PingSampleRange(from, to));
            i = last + 1;
        }

        return ranges;
    }

    private static bool IsAbove(PingSamplePoint sample, double limitMs) =>
        sample.IsSuccess && sample.LatencyMs > limitMs;
}

public static class PingTimeAxis
{
    public const double NarrowPlotWidth = 520;

    /// <summary>Wall-clock time; the culture supplies the separator.</summary>
    public static string FormatClock(long unixMs, CultureInfo culture, TimeZoneInfo? timeZone = null) =>
        ToLocal(unixMs, timeZone).ToString("HH:mm:ss", culture);

    public static DateTimeOffset ToLocal(long unixMs, TimeZoneInfo? timeZone = null) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(unixMs), timeZone ?? TimeZoneInfo.Local);

    /// <summary>Positions of the time labels as fractions of the plot width.</summary>
    public static IReadOnlyList<double> LabelFractions(double plotWidth) =>
        plotWidth < NarrowPlotWidth
            ? new[] { 0.0, 0.5, 1.0 }
            : new[] { 0.0, 0.2, 0.4, 0.6, 0.8, 1.0 };

    /// <summary>
    /// First sample time inside the window across all targets, so a chart for a short run does not
    /// leave the left part empty. Falls back to <paramref name="windowStartMs"/> without samples.
    /// </summary>
    public static long ActualStart(IEnumerable<IReadOnlyList<PingSamplePoint>> sampleLists, long windowStartMs, long windowEndMs)
    {
        long first = long.MaxValue;
        foreach (IReadOnlyList<PingSamplePoint> list in sampleLists)
        {
            foreach (PingSamplePoint s in list)
            {
                if (s.TimestampMs >= windowStartMs && s.TimestampMs <= windowEndMs && s.TimestampMs < first)
                {
                    first = s.TimestampMs;
                }
            }
        }

        return first == long.MaxValue || first >= windowEndMs ? windowStartMs : first;
    }

    /// <summary>The user's culture when it matches the app language, else that language's default.</summary>
    public static CultureInfo CultureFor(string language, CultureInfo userCulture) =>
        string.Equals(userCulture.TwoLetterISOLanguageName, language, StringComparison.OrdinalIgnoreCase)
            ? userCulture
            : CultureInfo.GetCultureInfo(language == "id" ? "id-ID" : "en-US");
}
