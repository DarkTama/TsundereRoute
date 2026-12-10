using System.Globalization;
using TsundereRoute.UI.Core.Localization;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class LocalizerTests
{
    [Fact]
    public void InitialLanguage_FollowsOsCultureWhenEmpty()
    {
        Localizer idLocalizer = new(osCultureProvider: () => new CultureInfo("id-ID"));
        Assert.Equal("id", idLocalizer.CurrentLanguage);
        Assert.Equal("Pengaturan", idLocalizer["Nav.Settings"]);

        Localizer enLocalizer = new(osCultureProvider: () => new CultureInfo("en-US"));
        Assert.Equal("en", enLocalizer.CurrentLanguage);
        Assert.Equal("Settings", enLocalizer["Nav.Settings"]);

        Localizer otherLocalizer = new(osCultureProvider: () => new CultureInfo("ja-JP"));
        Assert.Equal("en", otherLocalizer.CurrentLanguage);
        Assert.Equal("Settings", otherLocalizer["Nav.Settings"]);
    }

    [Fact]
    public void SetLanguage_SwitchesLiveAndRaisesPropertyChangedAndLanguageChanged()
    {
        Localizer localizer = new(osCultureProvider: () => new CultureInfo("en-US"));

        List<string?> changedProps = [];
        int languageChangedCount = 0;
        localizer.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);
        localizer.LanguageChanged += (_, _) => languageChangedCount++;

        Assert.Equal("Dashboard", localizer["Nav.Dashboard"]);

        localizer.SetLanguage("id");

        Assert.Equal("id", localizer.CurrentLanguage);
        Assert.Equal("id", localizer.ConfiguredLanguage);
        Assert.Equal("Dasbor", localizer["Nav.Dashboard"]);
        Assert.Equal(1, languageChangedCount);
        Assert.Contains("Item[]", changedProps);
        Assert.Contains(nameof(Localizer.CurrentLanguage), changedProps);

        // Switch back to system default ("")
        localizer.SetLanguage("");

        Assert.Equal("en", localizer.CurrentLanguage);
        Assert.Equal(string.Empty, localizer.ConfiguredLanguage);
        Assert.Equal("Dashboard", localizer["Nav.Dashboard"]);
        Assert.Equal(2, languageChangedCount);
    }

    [Fact]
    public void AllEnglishKeysExistInIndonesianCatalog()
    {
        foreach (string key in StringCatalog.English.Keys)
        {
            Assert.True(StringCatalog.Indonesian.ContainsKey(key), $"Missing Indonesian translation for key '{key}'.");
            Assert.False(string.IsNullOrWhiteSpace(StringCatalog.Indonesian[key]), $"Empty Indonesian translation for key '{key}'.");
        }
    }
}
