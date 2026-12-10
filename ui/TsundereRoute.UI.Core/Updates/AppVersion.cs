using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace TsundereRoute.UI.Core.Updates;

/// <summary>A released version: major.minor.patch with an optional prerelease label.</summary>
public sealed partial record AppVersion(int Major, int Minor, int Patch, string Prerelease)
{
    [GeneratedRegex(@"^v?(\d{1,9})\.(\d{1,9})\.(\d{1,9})(?:-([0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$")]
    private static partial Regex SemVerPattern();

    // "git describe" output between tags ("1.2.0-3-gabc1234", "1.2.0-dirty").
    [GeneratedRegex(@"(^\d+-g[0-9a-fA-F]+)|(dirty$)")]
    private static partial Regex DevBuildPattern();

    /// <summary>Returns null for anything that is not a release, including development builds.</summary>
    public static AppVersion? TryParse(string? text)
    {
        Match match = SemVerPattern().Match(text?.Trim() ?? string.Empty);
        if (!match.Success)
        {
            return null;
        }

        string prerelease = match.Groups[4].Value;
        if (DevBuildPattern().IsMatch(prerelease))
        {
            return null;
        }

        return new AppVersion(Number(1), Number(2), Number(3), prerelease);

        int Number(int group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>True when the final release <paramref name="latest"/> supersedes this version.</summary>
    public bool IsOlderThan(AppVersion latest)
    {
        int core = (Major, Minor, Patch).CompareTo((latest.Major, latest.Minor, latest.Patch));
        return core != 0 ? core < 0 : Prerelease.Length > 0 && latest.Prerelease.Length == 0;
    }

    /// <summary>The informational version of <paramref name="assembly"/> without build metadata.</summary>
    public static string Of(Assembly assembly)
    {
        string text = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? "dev";
        int metadata = text.IndexOf('+', StringComparison.Ordinal);
        return metadata >= 0 ? text[..metadata] : text;
    }

    public override string ToString() =>
        Prerelease.Length == 0 ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{Prerelease}";
}
