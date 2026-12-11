using System.Globalization;
using System.Text;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Settings;

namespace TsundereRoute.UI.Core.Traceroute;

public enum TracerouteVerdictSeverity
{
    Info,
    Success,
    Warning,
    Error
}

public sealed record TracerouteVerdictBanner(string Text, TracerouteVerdictSeverity Severity);

public static class TracerouteVerdictFormatter
{
    public static TracerouteVerdictBanner Format(
        TraceVerdict? verdict,
        int rounds,
        bool tsundereQuotes,
        ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        string kind = verdict?.Kind ?? TraceVerdictKind.Collecting;
        int hop = verdict?.Hop ?? 0;
        string suffix = tsundereQuotes ? "Tsundere" : "Neutral";
        CultureInfo culture = CultureInfo.CurrentCulture;

        return kind switch
        {
            TraceVerdictKind.Healthy => new TracerouteVerdictBanner(
                localizer[$"Traceroute.Verdict.Healthy.{suffix}"],
                TracerouteVerdictSeverity.Success),

            TraceVerdictKind.LocalNetwork => new TracerouteVerdictBanner(
                localizer[$"Traceroute.Verdict.LocalNetwork.{suffix}"],
                TracerouteVerdictSeverity.Error),

            TraceVerdictKind.IspOrBeyond => new TracerouteVerdictBanner(
                string.Format(culture, localizer[$"Traceroute.Verdict.IspOrBeyond.{suffix}"], hop),
                TracerouteVerdictSeverity.Warning),

            TraceVerdictKind.DestinationUnanswered => new TracerouteVerdictBanner(
                localizer[$"Traceroute.Verdict.DestinationUnanswered.{suffix}"],
                TracerouteVerdictSeverity.Warning),

            _ => new TracerouteVerdictBanner(
                string.Format(culture, localizer[$"Traceroute.Verdict.Collecting.{suffix}"], rounds),
                TracerouteVerdictSeverity.Info)
        };
    }
}

public static class TracerouteAdapterSelector
{
    public static IReadOnlyList<AdapterInfo> SelectConnectedAdapters(
        IEnumerable<AdapterInfo> adapters,
        string? primaryName = null,
        string? secondaryName = null)
    {
        ArgumentNullException.ThrowIfNull(adapters);

        AdapterInfo[] connected = adapters
            .Where(a => string.Equals(a.Status, "up", StringComparison.OrdinalIgnoreCase) &&
                        a.Ipv4.Any(ip => !string.IsNullOrWhiteSpace(ip) &&
                                         !ip.StartsWith("169.254.", StringComparison.Ordinal)))
            .ToArray();

        IReadOnlyList<AdapterInfo> preferred = AdapterVisibility.Filter(
            connected,
            showAll: false,
            primaryName,
            secondaryName);

        return preferred.Count > 0 ? preferred : connected;
    }
}

public static class TracerouteReportFormatter
{
    public static string FormatHopHost(TraceHopStats hop)
    {
        ArgumentNullException.ThrowIfNull(hop);

        if (string.IsNullOrWhiteSpace(hop.Address) || hop.Address == "*")
        {
            return "*";
        }

        return string.IsNullOrWhiteSpace(hop.Hostname)
            ? hop.Address
            : $"{hop.Hostname} ({hop.Address})";
    }

    public static string FormatMs(double value, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return value >= 0 ? $"{value.ToString("0.0", culture)} ms" : "--";
    }

    public static string FormatLoss(double lossPct, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return $"{lossPct.ToString("0.0", culture)}%";
    }

    public static bool IsLossyHop(TraceHopStats hop)
    {
        ArgumentNullException.ThrowIfNull(hop);
        return hop.Sent > 0 && hop.LossPct > 0;
    }

    public static string BuildTextReport(
        TraceStatus status,
        DateTimeOffset timestamp,
        bool tsundereQuotes,
        ILocalizer localizer,
        CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(culture);

        StringBuilder sb = new();
        sb.AppendLine(localizer["Traceroute.Report.Title"]);
        sb.Append(localizer["Traceroute.Report.Timestamp"]).Append(": ")
            .AppendLine(timestamp.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));

        string targetDisplay = string.IsNullOrWhiteSpace(status.TargetIp) ||
                               string.Equals(status.Target, status.TargetIp, StringComparison.OrdinalIgnoreCase)
            ? status.Target
            : $"{status.Target} [{status.TargetIp}]";
        sb.Append(localizer["Traceroute.Report.Target"]).Append(": ").AppendLine(targetDisplay);
        sb.Append(localizer["Traceroute.Report.MaxHops"]).Append(": ")
            .AppendLine(status.MaxHops.ToString(CultureInfo.InvariantCulture));

        foreach (TraceSessionStatus session in status.Sessions)
        {
            sb.AppendLine();
            string roundsText = string.Format(culture, localizer["Traceroute.Session.Rounds"], session.Rounds);
            sb.Append(localizer["Traceroute.Report.Adapter"]).Append(": ")
                .Append(session.Adapter);
            if (!string.IsNullOrWhiteSpace(session.SourceIp))
            {
                sb.Append(" (").Append(session.SourceIp).Append(')');
            }
            sb.Append(" - ").AppendLine(roundsText);

            TracerouteVerdictBanner verdict = TracerouteVerdictFormatter.Format(
                session.Verdict,
                session.Rounds,
                tsundereQuotes,
                localizer);
            sb.Append(localizer["Traceroute.Report.Verdict"]).Append(": ").AppendLine(verdict.Text);

            if (session.Hops.Count == 0)
            {
                sb.AppendLine(localizer["Traceroute.Report.NoHops"]);
                continue;
            }

            List<string[]> rows = new(session.Hops.Count + 1)
            {
                new[]
                {
                    localizer["Traceroute.Table.Hop"],
                    localizer["Traceroute.Table.Host"],
                    localizer["Traceroute.Table.Loss"],
                    localizer["Traceroute.Table.Last"],
                    localizer["Traceroute.Table.Avg"],
                    localizer["Traceroute.Table.Best"],
                    localizer["Traceroute.Table.Worst"],
                    localizer["Traceroute.Table.Jitter"]
                }
            };

            foreach (TraceHopStats hop in session.Hops)
            {
                rows.Add(new[]
                {
                    hop.Hop.ToString(CultureInfo.InvariantCulture),
                    FormatHopHost(hop),
                    FormatLoss(hop.LossPct, culture),
                    FormatMs(hop.LastMs, culture),
                    FormatMs(hop.AvgMs, culture),
                    FormatMs(hop.BestMs, culture),
                    FormatMs(hop.WorstMs, culture),
                    FormatMs(hop.JitterMs, culture)
                });
            }

            int[] widths = new int[rows[0].Length];
            foreach (string[] row in rows)
            {
                for (int c = 0; c < row.Length; c++)
                {
                    widths[c] = Math.Max(widths[c], row[c].Length);
                }
            }

            for (int r = 0; r < rows.Count; r++)
            {
                string[] row = rows[r];
                for (int c = 0; c < row.Length; c++)
                {
                    if (c > 0)
                    {
                        sb.Append("  ");
                    }

                    // Host column left-aligned; numeric columns right-aligned.
                    string cell = c == 1
                        ? row[c].PadRight(widths[c])
                        : row[c].PadLeft(widths[c]);
                    sb.Append(cell);
                }
                sb.AppendLine();

                if (r == 0)
                {
                    for (int c = 0; c < widths.Length; c++)
                    {
                        if (c > 0)
                        {
                            sb.Append("  ");
                        }
                        sb.Append(new string('-', widths[c]));
                    }
                    sb.AppendLine();
                }
            }
        }

        return sb.ToString().TrimEnd();
    }
}
