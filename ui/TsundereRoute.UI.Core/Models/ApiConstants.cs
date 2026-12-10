namespace TsundereRoute.UI.Core.Models;

public static class LinkMode
{
    public const string Auto = "auto";
    public const string ForcePrimary = "force_primary";
    public const string ForceSecondary = "force_secondary";
}

public static class ActiveLinkKind
{
    public const string Primary = "primary";
    public const string Secondary = "secondary";
    public const string None = "none";
}

public static class ProbeStateKind
{
    public const string Unknown = "UNKNOWN";
    public const string Healthy = "HEALTHY";
    public const string Degraded = "DEGRADED";
    public const string Down = "DOWN";
    public const string Disconnected = "DISCONNECTED";
}

public static class FailoverPolicyKind
{
    public const string Auto = "auto";
    public const string AskFirst = "ask_first";
}

public enum ConnectionState
{
    Connecting,
    Connected,
    BackendNotRunning,
    Unauthorized
}
