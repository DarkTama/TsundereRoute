using System.Globalization;

namespace TsundereRoute.UI.Core.Localization;

/// <summary>
/// The culture used to format numbers shown to the user (latency, loss, jitter). It follows the
/// app language, not the Windows regional settings: English gives "1.4 ms", Indonesian "1,4 ms".
/// </summary>
public static class AppCulture
{
    public static CultureInfo For(string? language) =>
        string.Equals(language, "id", StringComparison.OrdinalIgnoreCase)
            ? CultureInfo.GetCultureInfo("id-ID")
            : CultureInfo.GetCultureInfo("en-US");

    public static CultureInfo For(ILocalizer localizer) => For(localizer.CurrentLanguage);
}
