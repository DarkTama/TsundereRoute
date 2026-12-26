using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Widget;

public sealed record PinnedSelectionResult(
    IReadOnlyList<PingMonTargetStatus> PinnedTargets,
    IReadOnlyList<string> CleanedSavedPinnedIds,
    bool SavedIdsChanged,
    bool IsUsingDefault);

public static class WidgetTargetSelection
{
    public const int MaxPinnedTargets = 4;

    public static bool IsGatewayTarget(PingMonTargetStatus target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return string.Equals(target.Id, "gateway", StringComparison.OrdinalIgnoreCase);
    }

    public static string FormatTargetLabel(PingMonTargetStatus target)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (!string.IsNullOrWhiteSpace(target.Display))
        {
            return target.Display;
        }

        string name = !string.IsNullOrWhiteSpace(target.Name) ? target.Name.Trim() : target.Id.Trim();
        string ip = target.Ip?.Trim() ?? string.Empty;

        if (!string.IsNullOrEmpty(name) &&
            !string.IsNullOrEmpty(ip) &&
            !string.Equals(name, ip, StringComparison.OrdinalIgnoreCase))
        {
            return $"{name} [{ip}]";
        }

        return !string.IsNullOrEmpty(name) ? name : target.Id;
    }

    /// <summary>
    /// Host name only (no IP), for compact rows. Falls back to the IP, then the target id.
    /// If the target itself is an IP address, that IP is the host name.
    /// </summary>
    public static string FormatTargetHostName(PingMonTargetStatus target)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (!string.IsNullOrWhiteSpace(target.Name))
        {
            return target.Name.Trim();
        }

        if (!string.IsNullOrWhiteSpace(target.Ip))
        {
            return target.Ip.Trim();
        }

        return target.Id.Trim();
    }

    /// <summary>
    /// Host to hand to traceroute: the IP for the gateway (its name is just "gateway"),
    /// otherwise the host name, falling back to the IP.
    /// </summary>
    public static string GetTraceHost(PingMonTargetStatus target)
    {
        ArgumentNullException.ThrowIfNull(target);

        string ip = target.Ip?.Trim() ?? string.Empty;
        if (IsGatewayTarget(target) && ip.Length > 0)
        {
            return ip;
        }

        string name = target.Name?.Trim() ?? string.Empty;
        return name.Length > 0 ? name : (ip.Length > 0 ? ip : target.Id.Trim());
    }

    public static PingMonTargetStatus? SelectDefaultTarget(IReadOnlyList<PingMonTargetStatus> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);

        if (targets.Count == 0)
        {
            return null;
        }

        // First target that is not the gateway, has samples, and is not blocked.
        for (int i = 0; i < targets.Count; i++)
        {
            PingMonTargetStatus target = targets[i];
            if (target.Samples > 0 && !target.Blocked && !IsGatewayTarget(target))
            {
                return target;
            }
        }

        // Fallback when only gateway has samples or all non-gateway targets are blocked/pending.
        for (int i = 0; i < targets.Count; i++)
        {
            PingMonTargetStatus target = targets[i];
            if (target.Samples > 0 && !target.Blocked)
            {
                return target;
            }
        }

        return targets[0];
    }

    public static PinnedSelectionResult ResolvePinnedTargets(
        IReadOnlyList<string>? savedPinnedIds,
        IReadOnlyList<PingMonTargetStatus> availableTargets)
    {
        ArgumentNullException.ThrowIfNull(availableTargets);

        if (availableTargets.Count == 0)
        {
            IReadOnlyList<string> preserved = savedPinnedIds is { Count: > 0 }
                ? savedPinnedIds
                : [];
            return new PinnedSelectionResult([], preserved, SavedIdsChanged: false, IsUsingDefault: false);
        }

        HashSet<string> savedSet = new(StringComparer.OrdinalIgnoreCase);
        if (savedPinnedIds is not null)
        {
            for (int i = 0; i < savedPinnedIds.Count; i++)
            {
                string id = savedPinnedIds[i];
                if (!string.IsNullOrWhiteSpace(id))
                {
                    savedSet.Add(id);
                }
            }
        }

        List<PingMonTargetStatus> matchedTargets = new(Math.Min(MaxPinnedTargets, availableTargets.Count));
        List<string> cleanedIds = new(Math.Min(MaxPinnedTargets, availableTargets.Count));

        // Walk in Ping Tracer order so pinned hosts always preserve Ping Tracer order.
        if (savedSet.Count > 0)
        {
            for (int i = 0; i < availableTargets.Count && matchedTargets.Count < MaxPinnedTargets; i++)
            {
                PingMonTargetStatus target = availableTargets[i];
                if (savedSet.Contains(target.Id))
                {
                    matchedTargets.Add(target);
                    cleanedIds.Add(target.Id);
                }
            }
        }

        bool savedIdsChanged = !AreIdListsEqual(savedPinnedIds, cleanedIds);

        if (matchedTargets.Count > 0)
        {
            return new PinnedSelectionResult(
                PinnedTargets: matchedTargets,
                CleanedSavedPinnedIds: cleanedIds,
                SavedIdsChanged: savedIdsChanged,
                IsUsingDefault: false);
        }

        PingMonTargetStatus? defaultTarget = SelectDefaultTarget(availableTargets);
        IReadOnlyList<PingMonTargetStatus> fallback = defaultTarget is not null ? [defaultTarget] : [];

        return new PinnedSelectionResult(
            PinnedTargets: fallback,
            CleanedSavedPinnedIds: [],
            SavedIdsChanged: savedIdsChanged,
            IsUsingDefault: true);
    }

    public static IReadOnlyList<string> TogglePinned(
        IReadOnlyList<string>? savedPinnedIds,
        IReadOnlyList<PingMonTargetStatus> availableTargets,
        string targetId)
    {
        ArgumentNullException.ThrowIfNull(availableTargets);

        if (string.IsNullOrWhiteSpace(targetId) || availableTargets.Count == 0)
        {
            return savedPinnedIds ?? [];
        }

        PinnedSelectionResult current = ResolvePinnedTargets(savedPinnedIds, availableTargets);
        HashSet<string> nextSet = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < current.PinnedTargets.Count; i++)
        {
            nextSet.Add(current.PinnedTargets[i].Id);
        }

        if (nextSet.Contains(targetId))
        {
            nextSet.Remove(targetId);
        }
        else
        {
            if (nextSet.Count >= MaxPinnedTargets)
            {
                return current.PinnedTargets.Select(t => t.Id).ToList();
            }

            nextSet.Add(targetId);
        }

        if (nextSet.Count == 0)
        {
            return [];
        }

        List<string> ordered = new(Math.Min(MaxPinnedTargets, nextSet.Count));
        for (int i = 0; i < availableTargets.Count && ordered.Count < MaxPinnedTargets; i++)
        {
            string id = availableTargets[i].Id;
            if (nextSet.Contains(id))
            {
                ordered.Add(id);
            }
        }

        return ordered;
    }

    public static IReadOnlyList<string> ToggleIgnored(
        IReadOnlyList<string>? savedIgnoredIds,
        string targetId)
    {
        if (string.IsNullOrWhiteSpace(targetId))
        {
            return NormalizeIdList(savedIgnoredIds);
        }

        List<string> result = NormalizeIdList(savedIgnoredIds);
        int existingIndex = result.FindIndex(id => string.Equals(id, targetId, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
        {
            result.RemoveAt(existingIndex);
        }
        else
        {
            result.Add(targetId);
        }

        return result;
    }

    public static List<string> NormalizeIdList(IReadOnlyList<string>? ids)
    {
        List<string> result = [];
        if (ids is null || ids.Count == 0)
        {
            return result;
        }

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < ids.Count; i++)
        {
            string id = ids[i];
            if (!string.IsNullOrWhiteSpace(id) && seen.Add(id))
            {
                result.Add(id);
            }
        }

        return result;
    }

    private static bool AreIdListsEqual(IReadOnlyList<string>? original, IReadOnlyList<string> cleaned)
    {
        int origCount = original?.Count ?? 0;
        if (origCount != cleaned.Count)
        {
            return false;
        }

        for (int i = 0; i < cleaned.Count; i++)
        {
            if (!string.Equals(original![i], cleaned[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
