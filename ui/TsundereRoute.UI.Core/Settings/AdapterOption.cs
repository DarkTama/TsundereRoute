using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Settings;

public sealed class AdapterOption
{
    public AdapterOption(
        string name,
        string description,
        string type,
        string status,
        IReadOnlyList<string> ipv4,
        bool isMissing,
        bool isEnabled)
    {
        Name = name;
        Description = description;
        Type = type;
        Status = status;
        Ipv4 = ipv4;
        IsMissing = isMissing;
        IsEnabled = isEnabled;
    }

    public string Name { get; }
    public string Description { get; }
    public string Type { get; }
    public string Status { get; }
    public IReadOnlyList<string> Ipv4 { get; }
    public bool IsMissing { get; }
    public bool IsEnabled { get; }

    public string TypeGlyph => Type.ToLowerInvariant() switch
    {
        "ethernet" => "\uE839",
        "wifi" => "\uE701",
        _ => "\uE968"
    };

    public string SecondaryText
    {
        get
        {
            string ipText = Ipv4.Count > 0 ? string.Join(", ", Ipv4) : string.Empty;
            if (!string.IsNullOrWhiteSpace(Description) && !string.IsNullOrEmpty(ipText))
            {
                return $"{Description} · {ipText}";
            }

            if (!string.IsNullOrWhiteSpace(Description))
            {
                return Description;
            }

            return ipText;
        }
    }

    public static AdapterOption FromAdapterInfo(AdapterInfo info, bool isEnabled) =>
        new(
            info.Name,
            info.Description,
            info.Type,
            info.Status,
            info.Ipv4,
            isMissing: false,
            isEnabled: isEnabled);

    public static AdapterOption CreateMissing(string name, bool isEnabled) =>
        new(
            name,
            string.Empty,
            "other",
            "down",
            [],
            isMissing: true,
            isEnabled: isEnabled);
}
