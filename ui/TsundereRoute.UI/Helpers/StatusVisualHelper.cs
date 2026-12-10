using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Helpers;

public static class StatusVisualHelper
{
    public static Brush GetStateBrush(string? state, bool isFailoverActive = false)
    {
        string key = state?.ToUpperInvariant() switch
        {
            ProbeStateKind.Healthy when isFailoverActive => "StatusDegradedBrush",
            ProbeStateKind.Healthy => "StatusHealthyBrush",
            ProbeStateKind.Degraded => "StatusDegradedBrush",
            ProbeStateKind.Down or ProbeStateKind.Disconnected => "StatusDownBrush",
            _ => "StatusUnknownBrush"
        };

        if (Application.Current.Resources.TryGetValue(key, out object? brush) && brush is Brush resolved)
        {
            return resolved;
        }

        return (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
    }

    /// <summary>Caution orange for high ping (theme-aware, same as Ping Tracer's caution colour).</summary>
    public static Brush GetHighPingBrush()
    {
        if (Application.Current.Resources.TryGetValue("StatusHighPingBrush", out object? brush) &&
            brush is Brush resolved)
        {
            return resolved;
        }

        return GetStateBrush(ProbeStateKind.Degraded);
    }

    public static string GetLocalizedState(ILocalizer localizer, string? state) =>
        state?.ToUpperInvariant() switch
        {
            ProbeStateKind.Healthy => localizer["State.Healthy"],
            ProbeStateKind.Degraded => localizer["State.Degraded"],
            ProbeStateKind.Down => localizer["State.Down"],
            ProbeStateKind.Disconnected => localizer["State.Disconnected"],
            _ => localizer["State.Unknown"]
        };

    public static string GetLocalizedMode(ILocalizer localizer, string? mode) =>
        mode?.ToLowerInvariant() switch
        {
            LinkMode.Auto => localizer["Mode.Auto"],
            LinkMode.ForcePrimary => localizer["Mode.ForcePrimary"],
            LinkMode.ForceSecondary => localizer["Mode.ForceSecondary"],
            _ => mode ?? localizer["State.Unknown"]
        };
}
