using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Settings;

public enum WifiRowStatusKind
{
    Unavailable,
    Visible,
    NotInRange
}

public sealed record WifiRowStatus(
    WifiRowStatusKind Kind,
    int SignalBars,
    int? SignalPercent,
    bool IsConnected)
{
    public bool ShowSignal => Kind == WifiRowStatusKind.Visible;
    public bool ShowNotInRange => Kind == WifiRowStatusKind.NotInRange;
    public string SignalPercentText => SignalPercent.HasValue ? $"{SignalPercent.Value}%" : string.Empty;
}

public sealed record WifiSuggestionItem(
    string Ssid,
    int? SignalPercent,
    int SignalBars,
    bool IsConnected)
{
    public string SignalText => SignalPercent.HasValue ? $"{SignalPercent.Value}%" : string.Empty;
    public string DisplayText => SignalPercent.HasValue ? $"{Ssid} ({SignalPercent.Value}%)" : Ssid;
    public override string ToString() => DisplayText;
}

public static class WifiNetworkPresentation
{
    public static int ToSignalBars(int signalPercent)
    {
        int clamped = Math.Clamp(signalPercent, 0, 100);
        return clamped switch
        {
            <= 0 => 0,
            < 25 => 1,
            < 50 => 2,
            < 75 => 3,
            _ => 4
        };
    }

    public static WifiRowStatus MapRow(string? ssid, WifiNetworksResponse? response)
    {
        if (response is null || response.VisibilityUnavailable || string.IsNullOrWhiteSpace(ssid))
        {
            return new WifiRowStatus(WifiRowStatusKind.Unavailable, 0, null, false);
        }

        VisibleWifiNetwork? best = FindBestNetwork(response.Networks, ssid);
        if (best is null)
        {
            return new WifiRowStatus(WifiRowStatusKind.NotInRange, 0, null, false);
        }

        int clamped = Math.Clamp(best.SignalPercent, 0, 100);
        return new WifiRowStatus(
            WifiRowStatusKind.Visible,
            ToSignalBars(clamped),
            clamped,
            best.Connected);
    }

    public static string? GetUnavailableHintKey(WifiNetworksResponse? response)
    {
        if (response is null || !response.VisibilityUnavailable)
        {
            return null;
        }

        return string.Equals(response.Reason, "location_denied", StringComparison.OrdinalIgnoreCase)
            ? "Settings.WifiSignalUnavailableLocation"
            : "Settings.WifiSignalUnavailableGeneric";
    }

    public static IReadOnlyList<WifiSuggestionItem> BuildSuggestions(
        IEnumerable<string> availableProfiles,
        IEnumerable<string> existingPrioritySsids,
        string? query,
        WifiNetworksResponse? response)
    {
        HashSet<string> existing = new(existingPrioritySsids, StringComparer.Ordinal);
        string trimmed = query?.Trim() ?? string.Empty;
        Dictionary<string, VisibleWifiNetwork>? visibleBySsid = BuildVisibleLookup(response);

        List<(WifiSuggestionItem Item, int Index)> results = [];
        int index = 0;
        foreach (string profile in availableProfiles)
        {
            if (string.IsNullOrWhiteSpace(profile) || existing.Contains(profile))
            {
                continue;
            }
            if (!string.IsNullOrEmpty(trimmed) && !profile.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (visibleBySsid is not null && visibleBySsid.TryGetValue(profile, out VisibleWifiNetwork? net))
            {
                int pct = Math.Clamp(net.SignalPercent, 0, 100);
                results.Add((new WifiSuggestionItem(profile, pct, ToSignalBars(pct), net.Connected), index++));
            }
            else
            {
                results.Add((new WifiSuggestionItem(profile, null, 0, false), index++));
            }
        }

        return results
            .OrderByDescending(x => x.Item.SignalPercent.HasValue)
            .ThenByDescending(x => x.Item.SignalPercent ?? -1)
            .ThenBy(x => x.Index)
            .Select(x => x.Item)
            .ToList();
    }

    private static Dictionary<string, VisibleWifiNetwork>? BuildVisibleLookup(WifiNetworksResponse? response)
    {
        if (response is null || response.VisibilityUnavailable)
        {
            return null;
        }

        Dictionary<string, VisibleWifiNetwork> map = new(StringComparer.Ordinal);
        foreach (VisibleWifiNetwork net in response.Networks)
        {
            if (string.IsNullOrWhiteSpace(net.Ssid))
            {
                continue;
            }
            if (!map.TryGetValue(net.Ssid, out VisibleWifiNetwork? cur) || net.SignalPercent > cur.SignalPercent)
            {
                map[net.Ssid] = cur is null
                    ? net
                    : net with { Connected = cur.Connected || net.Connected, HasProfile = cur.HasProfile || net.HasProfile };
            }
        }
        return map;
    }

    private static VisibleWifiNetwork? FindBestNetwork(IReadOnlyList<VisibleWifiNetwork> networks, string ssid)
    {
        VisibleWifiNetwork? best = null;
        foreach (VisibleWifiNetwork net in networks)
        {
            if (!string.Equals(net.Ssid, ssid, StringComparison.Ordinal))
            {
                continue;
            }
            if (best is null)
            {
                best = net;
            }
            else
            {
                best = best with
                {
                    SignalPercent = Math.Max(best.SignalPercent, net.SignalPercent),
                    Connected = best.Connected || net.Connected,
                    HasProfile = best.HasProfile || net.HasProfile
                };
            }
        }
        return best;
    }
}
