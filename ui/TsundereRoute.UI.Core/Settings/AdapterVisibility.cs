using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Settings;

/// <summary>
/// Decides which adapters the Settings dropdowns list. Virtual and tunnel adapters (Wi-Fi Direct,
/// Bluetooth PAN, TAP/TUN, Hyper-V vEthernet, ...) are hidden unless "show all" is on. An adapter
/// that is currently configured as primary or secondary is always listed.
/// </summary>
public static class AdapterVisibility
{
    public static bool IsVisible(AdapterInfo adapter, bool showAll, string? primaryName, string? secondaryName)
    {
        ArgumentNullException.ThrowIfNull(adapter);

        if (showAll || !adapter.Virtual)
        {
            return true;
        }

        return IsSameName(adapter.Name, primaryName) || IsSameName(adapter.Name, secondaryName);
    }

    public static IReadOnlyList<AdapterInfo> Filter(
        IEnumerable<AdapterInfo> adapters,
        bool showAll,
        string? primaryName,
        string? secondaryName)
    {
        ArgumentNullException.ThrowIfNull(adapters);

        return adapters
            .Where(a => IsVisible(a, showAll, primaryName, secondaryName))
            .ToArray();
    }

    private static bool IsSameName(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) &&
        !string.IsNullOrWhiteSpace(b) &&
        string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
