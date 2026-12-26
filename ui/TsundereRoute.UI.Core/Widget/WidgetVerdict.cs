using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Widget;

public enum WidgetTargetHealthState
{
    /// <summary>No usable answer yet (never replied, blocked, or no samples).</summary>
    Unknown,
    Ok,
    /// <summary>Last reply is above the high ping limit.</summary>
    Slow,
    /// <summary>Down by the widget rule: 3 consecutive timeouts after at least one reply.</summary>
    Down
}

public enum WidgetVerdictKind
{
    /// <summary>Nothing to say yet (no data).</summary>
    None,
    AllGood,
    Upstream,
    LocalNetwork,
    Failover,
    NoLink
}

public enum WidgetVerdictSeverity
{
    Good,
    Warning,
    Bad
}

public sealed record WidgetTargetHealth(string Id, string Name, bool IsGateway, WidgetTargetHealthState State);

public sealed record WidgetVerdictResult(
    WidgetVerdictKind Kind,
    WidgetVerdictSeverity Severity,
    IReadOnlyList<WidgetTargetHealth> Problems,
    int OkCount,
    bool HasGateway,
    bool FailoverActive)
{
    public static WidgetVerdictResult Empty { get; } =
        new(WidgetVerdictKind.None, WidgetVerdictSeverity.Good, [], 0, false, false);

    public bool HasProblems => Problems.Count > 0;
}

/// <summary>
/// Builds the one-line verdict of the expanded widget ("is it my network or my ISP?") and the
/// problem list for the compact badge. Pure logic: no UI, no clock.
/// </summary>
public static class WidgetVerdict
{
    public const int MaxNamedProblems = 2;

    /// <summary>
    /// Classifies one target. <paramref name="isDown"/> comes from <see cref="WidgetDownDetector"/>,
    /// so hosts that never replied are never down, and blocked hosts stay unknown.
    /// </summary>
    public static WidgetTargetHealthState Classify(PingMonTargetStatus target, bool isDown, int highPingMs)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (target.Blocked)
        {
            return WidgetTargetHealthState.Unknown;
        }

        if (isDown)
        {
            return WidgetTargetHealthState.Down;
        }

        if (target.Stats.LastMs >= 0)
        {
            return HighPingThreshold.IsHigh(target.Stats.LastMs, highPingMs)
                ? WidgetTargetHealthState.Slow
                : WidgetTargetHealthState.Ok;
        }

        // A single lost probe is not a verdict: only the 3-timeout rule (isDown) counts as not replying.
        return WidgetTargetHealthState.Unknown;
    }

    /// <summary>Classifies every non-ignored target, in Ping Tracer order.</summary>
    public static IReadOnlyList<WidgetTargetHealth> BuildHealth(
        IReadOnlyList<PingMonTargetStatus> targets,
        IReadOnlyCollection<string>? ignoredTargetIds,
        Func<string, bool> isDown,
        int highPingMs)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(isDown);

        HashSet<string> ignored = ignoredTargetIds is { Count: > 0 }
            ? new HashSet<string>(ignoredTargetIds, StringComparer.OrdinalIgnoreCase)
            : [];

        List<WidgetTargetHealth> result = new(targets.Count);
        foreach (PingMonTargetStatus target in targets)
        {
            if (ignored.Contains(target.Id))
            {
                continue;
            }

            result.Add(new WidgetTargetHealth(
                target.Id,
                WidgetTargetSelection.FormatTargetHostName(target),
                WidgetTargetSelection.IsGatewayTarget(target),
                Classify(target, isDown(target.Id), highPingMs)));
        }

        return result;
    }

    public static WidgetVerdictResult Evaluate(
        IReadOnlyList<WidgetTargetHealth> targets,
        bool failoverActive,
        bool noActiveLink)
    {
        ArgumentNullException.ThrowIfNull(targets);

        bool hasGateway = false;
        bool gatewayDown = false;
        int okCount = 0;
        List<WidgetTargetHealth> problems = [];

        foreach (WidgetTargetHealth target in targets)
        {
            if (target.IsGateway)
            {
                hasGateway = true;
                gatewayDown |= target.State == WidgetTargetHealthState.Down;
            }

            switch (target.State)
            {
                case WidgetTargetHealthState.Ok:
                    okCount++;
                    break;
                case WidgetTargetHealthState.Slow:
                case WidgetTargetHealthState.Down:
                    problems.Add(target);
                    break;
            }
        }

        // Down first, then slow; Ping Tracer order inside each group.
        List<WidgetTargetHealth> ordered = problems
            .Select((target, index) => (target, index))
            .OrderBy(pair => pair.target.State == WidgetTargetHealthState.Down ? 0 : 1)
            .ThenBy(pair => pair.index)
            .Select(pair => pair.target)
            .ToList();

        if (noActiveLink)
        {
            return new WidgetVerdictResult(WidgetVerdictKind.NoLink, WidgetVerdictSeverity.Bad, ordered, okCount, hasGateway, failoverActive);
        }

        if (gatewayDown)
        {
            return new WidgetVerdictResult(WidgetVerdictKind.LocalNetwork, WidgetVerdictSeverity.Bad, ordered, okCount, hasGateway, failoverActive);
        }

        bool anyDestinationProblem = ordered.Any(static t => !t.IsGateway);
        if (failoverActive)
        {
            return new WidgetVerdictResult(WidgetVerdictKind.Failover, WidgetVerdictSeverity.Warning, ordered, okCount, hasGateway, true);
        }

        if (anyDestinationProblem)
        {
            return new WidgetVerdictResult(WidgetVerdictKind.Upstream, WidgetVerdictSeverity.Warning, ordered, okCount, hasGateway, false);
        }

        // A slow gateway is not an upstream problem and not "all good" either; stay quiet until it is down.
        if (ordered.Count == 0 && okCount > 0)
        {
            return new WidgetVerdictResult(WidgetVerdictKind.AllGood, WidgetVerdictSeverity.Good, ordered, okCount, hasGateway, false);
        }

        return new WidgetVerdictResult(WidgetVerdictKind.None, WidgetVerdictSeverity.Good, ordered, okCount, hasGateway, false);
    }

    /// <summary>Verdict text for the widget line, localized with the <c>Widget.Verdict.</c> keys.</summary>
    public static string FormatText(WidgetVerdictResult result, ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(localizer);

        switch (result.Kind)
        {
            case WidgetVerdictKind.AllGood:
            {
                int destinations = result.OkCount - (result.HasGateway ? 1 : 0);
                if (result.HasGateway && destinations > 0)
                {
                    return localizer.Format("Widget.Verdict.Ok", destinations);
                }

                if (result.HasGateway)
                {
                    return localizer["Widget.Verdict.OkGatewayOnly"];
                }

                return localizer.Format("Widget.Verdict.OkNoGateway", result.OkCount);
            }

            case WidgetVerdictKind.Upstream:
                return localizer.Format("Widget.Verdict.Upstream", FormatProblemNames(result.Problems, localizer));

            case WidgetVerdictKind.LocalNetwork:
                return localizer[result.FailoverActive ? "Widget.Verdict.LocalFailover" : "Widget.Verdict.Local"];

            case WidgetVerdictKind.Failover:
                return localizer["Widget.Verdict.Failover"];

            case WidgetVerdictKind.NoLink:
                return localizer["Widget.Verdict.NoLink"];

            default:
                return string.Empty;
        }
    }

    /// <summary>"a slow, b not replying, +1 more": at most two names, then a count.</summary>
    public static string FormatProblemNames(IReadOnlyList<WidgetTargetHealth> problems, ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(problems);
        ArgumentNullException.ThrowIfNull(localizer);

        List<WidgetTargetHealth> destinations = problems.Where(static p => !p.IsGateway).ToList();
        IEnumerable<string> named = destinations
            .Take(MaxNamedProblems)
            .Select(p => localizer.Format(
                p.State == WidgetTargetHealthState.Down ? "Widget.Verdict.NoReply" : "Widget.Verdict.Slow",
                p.Name));

        string text = string.Join(", ", named);
        int extra = destinations.Count - MaxNamedProblems;
        return extra > 0
            ? $"{text}, {localizer.Format("Widget.Verdict.More", extra)}"
            : text;
    }

    /// <summary>Plain list of problem host names for the compact badge tooltip.</summary>
    public static string FormatBadgeTooltip(WidgetVerdictResult result, ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(localizer);

        return string.Join("\n", result.Problems.Select(p => localizer.Format(
            p.State == WidgetTargetHealthState.Down ? "Widget.Verdict.NoReply" : "Widget.Verdict.Slow",
            p.Name)));
    }
}
