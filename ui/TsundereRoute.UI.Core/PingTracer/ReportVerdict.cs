using System.Globalization;
using TsundereRoute.UI.Core.Localization;

namespace TsundereRoute.UI.Core.PingTracer;

public enum ReportVerdictKind
{
    AllGood,
    /// <summary>The gateway itself drops pings: the problem is inside the local network.</summary>
    LocalNetwork,
    /// <summary>The gateway is fine but several destinations fail together.</summary>
    UpstreamIsp,
    /// <summary>The gateway is fine and only single destinations fail.</summary>
    SingleDestination,
    /// <summary>No gateway among the targets: only the spread of the failures is known.</summary>
    SeveralDestinationsNoGateway,
    /// <summary>Only a few brief drops (each under 3 s) hit several hosts at once; the gateway is fine.</summary>
    MostlyStable
}

/// <summary>The automatic conclusion on top of the report, written for an ISP technician.</summary>
public sealed record ReportVerdictResult(
    ReportVerdictKind Kind,
    string Label,
    string Findings,
    string Conclusion)
{
    public bool IsProblem => Kind != ReportVerdictKind.AllGood && Kind != ReportVerdictKind.MostlyStable;
}

public static class ReportVerdict
{
    /// <summary>Gateway loss at or above this percentage counts as a failing gateway.</summary>
    public const double GatewayLossThresholdPct = 1.0;

    /// <summary>A drop at least this long (seconds) is no longer a brief blip.</summary>
    public const int BriefDropMaxSeconds = 3;

    /// <summary>This many major events in the window count as a pattern, however short each one is.</summary>
    public const int RepeatedMajorEventCount = 3;

    public static ReportVerdictResult Build(
        IReadOnlyList<PingTargetSamples> targets,
        long intervalMs,
        long windowEndMs,
        ILocalizer loc,
        CultureInfo culture)
    {
        string Text(string key, params object[] args) => string.Format(culture, loc[key], args);

        PingRtoBreakdown breakdown = PingRtoAnalysis.Analyze(targets, intervalMs, windowEndMs);
        PingTargetSamples? gateway = targets.FirstOrDefault(t => t.IsGateway && t.Samples.Count > 0);
        IReadOnlyList<PingRtoEvent> major = breakdown.SignificantEvents;

        double gatewayLoss = 0;
        double gatewayAvg = 0;
        bool gatewayFailing = false;
        if (gateway is not null)
        {
            ComputedPingStats stats = PingStatsCalculator.Compute(gateway.Samples);
            gatewayLoss = stats.LossPct;
            gatewayAvg = stats.AvgMs;
            bool longGatewayEvent = breakdown.AllEvents.Any(e => e.IncludesGateway && e.Seconds >= 3);
            gatewayFailing = gatewayLoss >= GatewayLossThresholdPct || longGatewayEvent;
        }

        // Several destinations down together, not counting the gateway.
        bool externalTogether = major.Any(e => e.Hosts.Count(h => !IsGatewayName(targets, h)) >= 2);

        bool brief = IsBriefOnly(major);
        bool serious = externalTogether && !brief &&
            (major.Any(e => e.Hosts.Count(h => !IsGatewayName(targets, h)) >= 2 && e.Seconds >= BriefDropMaxSeconds) ||
             major.Count >= RepeatedMajorEventCount);

        ReportVerdictKind kind;
        if (gatewayFailing)
        {
            kind = ReportVerdictKind.LocalNetwork;
        }
        else if (serious)
        {
            kind = gateway is null ? ReportVerdictKind.SeveralDestinationsNoGateway : ReportVerdictKind.UpstreamIsp;
        }
        else if (externalTogether && brief)
        {
            kind = ReportVerdictKind.MostlyStable;
        }
        else if (breakdown.AllEvents.Count > 0)
        {
            kind = ReportVerdictKind.SingleDestination;
        }
        else
        {
            kind = ReportVerdictKind.AllGood;
        }

        List<string> findings = [];
        if (gateway is not null)
        {
            findings.Add(Text(
                gatewayFailing ? "Report.Verdict.Gateway.Bad" : "Report.Verdict.Gateway.Ok",
                gatewayLoss.ToString("0.#", culture),
                gatewayAvg.ToString("0.#", culture)));
        }
        else
        {
            findings.Add(loc["Report.Verdict.Gateway.None"]);
        }

        if (major.Count == 0)
        {
            findings.Add(breakdown.AllEvents.Count == 0
                ? loc["Report.Verdict.Events.None"]
                : Text("Report.Verdict.Events.OnlyMinor", breakdown.AllEvents.Count));
        }
        else
        {
            findings.Add(Text("Report.Verdict.Events.Major", major.Count));
            PingRtoEvent worst = major
                .OrderByDescending(e => e.IncludesGateway ? 1 : 0)
                .ThenByDescending(e => e.Hosts.Count)
                .ThenByDescending(e => e.Seconds)
                .ThenBy(e => e.StartMs)
                .First();
            string range = $"{PingTimeAxis.FormatClock(worst.StartMs, culture)}–{PingTimeAxis.FormatClock(worst.EndMs, culture)}";
            findings.Add(Text("Report.Verdict.Events.Worst", range, worst.Seconds, worst.Hosts.Count, Math.Max(worst.Hosts.Count, targets.Count)));
        }

        string conclusion = kind switch
        {
            ReportVerdictKind.LocalNetwork => loc["Report.Verdict.Conclusion.Local"],
            ReportVerdictKind.UpstreamIsp => loc["Report.Verdict.Conclusion.Upstream"],
            ReportVerdictKind.SeveralDestinationsNoGateway => loc["Report.Verdict.Conclusion.NoGateway"],
            ReportVerdictKind.MostlyStable => BriefConclusion(major, Text),
            ReportVerdictKind.SingleDestination => Text(
                "Report.Verdict.Conclusion.Single",
                FormatHosts(breakdown.AllEvents.SelectMany(e => e.Hosts).Distinct(StringComparer.Ordinal).ToArray())),
            _ => loc["Report.Verdict.Conclusion.Good"]
        };

        return new ReportVerdictResult(kind, loc["Report.Verdict.Label"], string.Join(" ", findings), conclusion);
    }

    /// <summary>Few major events, none of them 3 s or longer.</summary>
    internal static bool IsBriefOnly(IReadOnlyList<PingRtoEvent> major) =>
        major.Count > 0 &&
        major.Count < RepeatedMajorEventCount &&
        major.All(e => e.Seconds < BriefDropMaxSeconds);

    private static string BriefConclusion(IReadOnlyList<PingRtoEvent> major, Func<string, object[], string> text)
    {
        int longest = major.Max(e => e.Seconds);
        if (major.Count == 1)
        {
            return text("Report.Verdict.Conclusion.Stable.One", [longest]);
        }

        bool same = major.All(e => e.Seconds == longest);
        return text(same ? "Report.Verdict.Conclusion.Stable.Same" : "Report.Verdict.Conclusion.Stable.Varied", [major.Count, longest]);
    }

    private static bool IsGatewayName(IReadOnlyList<PingTargetSamples> targets, string host) =>
        targets.Any(t => t.IsGateway && string.Equals(t.Name, host, StringComparison.Ordinal));

    private static string FormatHosts(IReadOnlyList<string> hosts) =>
        LatencyReportBuilder.FormatHostsSingleLine(hosts, 60);
}
