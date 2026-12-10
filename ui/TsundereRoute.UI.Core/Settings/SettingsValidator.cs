using TsundereRoute.UI.Core.Widget;
using System.Net;

namespace TsundereRoute.UI.Core.Settings;

public static class SettingsRanges
{
    public const int ProbeIntervalMsMin = 500;
    public const int ProbeIntervalMsMax = 60000;

    public const int ProbeTimeoutMsMin = 200;
    public const int ProbeTimeoutMsMax = 30000;

    public const int ThresholdMin = 1;
    public const int ThresholdMax = 100;

    public const int WifiRoamCooldownSecMin = 1;
    public const int WifiRoamCooldownSecMax = 3600;

    public const int ToastCooldownSecMin = 0;
    public const int ToastCooldownSecMax = 3600;
    public const int HighPingMsMin = HighPingThreshold.MinMs;
    public const int HighPingMsMax = HighPingThreshold.MaxMs;

    public const int MetricMin = 1;
    public const int MetricMax = 9999;
}

public static class SettingsValidator
{
    public static bool IsValidIntegerInRange(double value, int min, int max)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return false;
        }

        if (Math.Abs(value - Math.Truncate(value)) > 0.0001)
        {
            return false;
        }

        return value >= min && value <= max;
    }

    public static string? ValidateAdapters(string? primary, string? secondary)
    {
        if (string.IsNullOrWhiteSpace(primary))
        {
            return "Settings.Error.PrimaryAdapterRequired";
        }

        if (string.IsNullOrWhiteSpace(secondary))
        {
            return "Settings.Error.SecondaryAdapterRequired";
        }

        if (string.Equals(primary.Trim(), secondary.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return "Settings.Error.AdaptersMustDiffer";
        }

        return null;
    }

    /// <summary>
    /// Validates a probe target in host or host:port form (supports IPv4, [IPv6]:port, IPv6, and hostnames).
    /// </summary>
    public static (bool IsValid, string? ErrorKey, string Normalized) ValidateProbeTarget(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return (false, "Settings.Error.ProbeTargetEmpty", string.Empty);
        }

        string trimmed = rawInput.Trim();
        if (trimmed.Any(char.IsWhiteSpace))
        {
            return (false, "Settings.Error.ProbeTargetInvalid", trimmed);
        }

        string hostPart;
        string? portPart = null;

        if (trimmed.StartsWith('['))
        {
            int closeBracket = trimmed.IndexOf(']');
            if (closeBracket <= 1)
            {
                return (false, "Settings.Error.ProbeTargetInvalid", trimmed);
            }

            hostPart = trimmed[1..closeBracket];
            string remainder = trimmed[(closeBracket + 1)..];
            if (!string.IsNullOrEmpty(remainder))
            {
                if (!remainder.StartsWith(':'))
                {
                    return (false, "Settings.Error.ProbeTargetInvalid", trimmed);
                }

                portPart = remainder[1..];
            }

            if (!IPAddress.TryParse(hostPart, out _))
            {
                return (false, "Settings.Error.ProbeTargetInvalid", trimmed);
            }
        }
        else if (IPAddress.TryParse(trimmed, out _))
        {
            // Bare IPv4 or bare IPv6 without port
            return (true, null, trimmed);
        }
        else
        {
            int colonIndex = trimmed.LastIndexOf(':');
            if (colonIndex >= 0)
            {
                // If there are multiple colons and it wasn't valid bare IPv6, it's invalid
                if (trimmed.IndexOf(':') != colonIndex)
                {
                    return (false, "Settings.Error.ProbeTargetInvalid", trimmed);
                }

                hostPart = trimmed[..colonIndex];
                portPart = trimmed[(colonIndex + 1)..];
            }
            else
            {
                hostPart = trimmed;
            }
        }

        if (portPart is not null)
        {
            if (!int.TryParse(portPart, out int port) || port < 1 || port > 65535)
            {
                return (false, "Settings.Error.ProbeTargetInvalidPort", trimmed);
            }
        }

        if (string.IsNullOrEmpty(hostPart))
        {
            return (false, "Settings.Error.ProbeTargetInvalid", trimmed);
        }

        if (!IPAddress.TryParse(hostPart, out _) && !IsValidHostname(hostPart))
        {
            return (false, "Settings.Error.ProbeTargetInvalid", trimmed);
        }

        return (true, null, trimmed);
    }

    private static bool IsValidHostname(string host)
    {
        if (host.Length > 253 || host.StartsWith('.') || host.EndsWith('.'))
        {
            return false;
        }

        string[] labels = host.Split('.');
        foreach (string label in labels)
        {
            if (label.Length == 0 || label.Length > 63)
            {
                return false;
            }

            if (label.StartsWith('-') || label.EndsWith('-'))
            {
                return false;
            }

            foreach (char c in label)
            {
                if (!char.IsLetterOrDigit(c) && c != '-')
                {
                    return false;
                }
            }
        }

        return true;
    }
}
