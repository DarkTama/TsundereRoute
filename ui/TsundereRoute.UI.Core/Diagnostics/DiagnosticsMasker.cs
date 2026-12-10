using System.Net;
using System.Net.Sockets;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TsundereRoute.UI.Core.Diagnostics;

/// <summary>
/// Removes personal data from diagnostics. One instance is used for a whole
/// export so the same value gets the same placeholder in every file.
/// </summary>
public sealed partial class DiagnosticsMasker
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // Keeps placeholders such as <user> readable.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly string[] PublicAddresses = new[] { "0.0.0.0", "1.1.1.1", "8.8.8.8", "9.9.9.9", "255.255.255.255" };

    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _ipv4 = new(StringComparer.Ordinal);
    private readonly Dictionary<IPAddress, string> _ipv6 = new();
    private readonly HashSet<string> _tokens = new(StringComparer.Ordinal);
    private Regex? _namePattern;
    private int _ssidCount;

    [GeneratedRegex(@"(?i)Bearer\s+[A-Za-z0-9._~+/=-]+")]
    private static partial Regex BearerPattern();

    // Backend tokens are 32 random bytes in hex; logs may hold one from an earlier run.
    [GeneratedRegex(@"(?<![0-9A-Fa-f])[0-9A-Fa-f]{64}(?![0-9A-Fa-f])")]
    private static partial Regex HexTokenPattern();

    [GeneratedRegex(@"(?i)([A-Z]:[\\/]+Users[\\/]+)[^\\/:""'\r\n]+")]
    private static partial Regex ProfilePathPattern();

    [GeneratedRegex(@"S-1-(?:5-21|12-1)(?:-\d+)+")]
    private static partial Regex SidPattern();

    [GeneratedRegex(@"(?<![0-9A-Fa-f])[0-9A-Fa-f]{2}([:-])(?:[0-9A-Fa-f]{2}\1){4}[0-9A-Fa-f]{2}(?![0-9A-Fa-f])")]
    private static partial Regex MacPattern();

    [GeneratedRegex(@"(?<![0-9A-Za-z_:.])[0-9A-Fa-f]{0,4}:[0-9A-Fa-f]{0,4}:[0-9A-Fa-f:.]*(?:%[0-9A-Za-z_]+)?")]
    private static partial Regex Ipv6Candidate();

    [GeneratedRegex(@"(?<!\d|\d\.)(?:\d{1,3}\.){3}\d{1,3}(?!\d|\.\d)")]
    private static partial Regex Ipv4Pattern();

    public void AddSsid(string? ssid)
    {
        if (!string.IsNullOrWhiteSpace(ssid) && !_names.ContainsKey(ssid))
        {
            _names[ssid] = $"ssid-{++_ssidCount}";
            _namePattern = null;
        }
    }

    public void AddUserName(string? name) => AddName(name, "<user>");

    public void AddHostName(string? name) => AddName(name, "<host>");

    public void AddToken(string? token)
    {
        if (!string.IsNullOrWhiteSpace(token))
        {
            _tokens.Add(token);
        }
    }

    public string Mask(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        foreach (string token in _tokens)
        {
            text = text.Replace(token, "<token>", StringComparison.OrdinalIgnoreCase);
        }

        text = BearerPattern().Replace(text, "Bearer <token>");
        text = HexTokenPattern().Replace(text, "<token>");

        // One pass over all names, longest first, so placeholders are not matched again.
        if (_names.Count > 0)
        {
            _namePattern ??= new Regex(
                @"(?<![\p{L}\p{Nd}])(?:" +
                string.Join('|', _names.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape)) +
                @")(?![\p{L}\p{Nd}])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            text = _namePattern.Replace(text, m => _names.GetValueOrDefault(m.Value, "<masked>"));
        }

        text = ProfilePathPattern().Replace(text, "$1<user>");
        text = SidPattern().Replace(text, "<sid>");
        text = MacPattern().Replace(text, "xx:xx:xx:xx:xx:xx");
        text = Ipv6Candidate().Replace(text, MaskIpv6);
        return Ipv4Pattern().Replace(text, MaskIpv4);
    }

    /// <summary>Masks every string value of a JSON document; other text is masked as it is.</summary>
    public string MaskJson(string json)
    {
        try
        {
            JsonNode? node = JsonNode.Parse(json);
            return node is null ? Mask(json) : MaskNode(node)!.ToJsonString(JsonOptions);
        }
        catch (JsonException)
        {
            return Mask(json);
        }
    }

    private JsonNode? MaskNode(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                JsonObject maskedObject = new();
                foreach ((string key, JsonNode? value) in obj)
                {
                    maskedObject[key] = key.Equals("token", StringComparison.OrdinalIgnoreCase)
                        ? JsonValue.Create("<token>")
                        : MaskNode(value);
                }

                return maskedObject;

            case JsonArray array:
                JsonArray maskedArray = new();
                foreach (JsonNode? item in array)
                {
                    maskedArray.Add(MaskNode(item));
                }

                return maskedArray;

            case JsonValue value when value.TryGetValue(out string? text):
                return JsonValue.Create(Mask(text));

            default:
                return node?.DeepClone();
        }
    }

    private void AddName(string? name, string placeholder)
    {
        string trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length > 1 && !_names.ContainsKey(trimmed))
        {
            _names[trimmed] = placeholder;
            _namePattern = null;
        }
    }

    private string MaskIpv4(Match match)
    {
        string text = match.Value;
        if (text.Split('.').Any(part => int.Parse(part, System.Globalization.CultureInfo.InvariantCulture) > 255) ||
            text.StartsWith("127.", StringComparison.Ordinal) ||
            PublicAddresses.Contains(text))
        {
            return text;
        }

        if (!_ipv4.TryGetValue(text, out string? placeholder))
        {
            placeholder = $"x.x.x.{_ipv4.Count + 1}";
            _ipv4[text] = placeholder;
        }

        return placeholder;
    }

    private string MaskIpv6(Match match)
    {
        // The candidate can carry the punctuation that follows an address.
        string text = match.Value;
        for (int end = text.Length; end > 1; end--)
        {
            string candidate = text[..end];
            if (candidate.Count(c => c == ':') >= 2 &&
                IPAddress.TryParse(candidate, out IPAddress? address) &&
                address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.IPv6Any))
                {
                    return text;
                }

                if (!_ipv6.TryGetValue(address, out string? placeholder))
                {
                    placeholder = $"ipv6-{_ipv6.Count + 1}";
                    _ipv6[address] = placeholder;
                }

                return placeholder + text[end..];
            }

            if (text[end - 1] is not (':' or '.'))
            {
                break;
            }
        }

        return text;
    }
}
