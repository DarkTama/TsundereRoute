using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.PingTracer;

/// <summary>Splits a Ping Tracer target into the host name and the (optional) IP shown beside it.</summary>
public static class TargetHostNames
{
    /// <summary>Host name only (no IP); a target that is a bare IP keeps its IP.</summary>
    public static string HostOnly(PingMonTargetStatus target)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (!string.IsNullOrWhiteSpace(target.Name))
        {
            return target.Name;
        }

        string display = target.Display ?? string.Empty;
        int bracket = display.IndexOf(" [", StringComparison.Ordinal);
        if (bracket > 0)
        {
            display = display[..bracket];
        }

        return string.IsNullOrWhiteSpace(display) ? target.Id : display;
    }

    /// <summary>
    /// The IP to show under the host name, or null when the target has no IP or its name already is the IP.
    /// </summary>
    public static string? SecondaryIp(PingMonTargetStatus target)
    {
        ArgumentNullException.ThrowIfNull(target);

        string ip = target.Ip?.Trim() ?? string.Empty;
        if (ip.Length == 0)
        {
            return null;
        }

        string name = HostOnly(target).Trim();
        return string.Equals(name, ip, StringComparison.OrdinalIgnoreCase) ? null : ip;
    }
}
