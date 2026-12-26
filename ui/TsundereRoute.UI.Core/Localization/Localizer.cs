using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using TsundereRoute.UI.Core.Services;

namespace TsundereRoute.UI.Core.Localization;

public interface ILocalizer : INotifyPropertyChanged
{
    string CurrentLanguage { get; }
    string ConfiguredLanguage { get; }
    string this[string key] { get; }
    event EventHandler? LanguageChanged;

    string GetString(string key);
    string Format(string key, params object[] args);
    void SetLanguage(string? languageCode);
}

public sealed class Localizer : ObservableObject, ILocalizer
{
    private readonly Func<CultureInfo> _osCultureProvider;
    private readonly IUiDispatcher _dispatcher;
    private string _configuredLanguage = string.Empty;
    private string _currentLanguage;

    public Localizer(IUiDispatcher? dispatcher = null, Func<CultureInfo>? osCultureProvider = null)
    {
        _dispatcher = dispatcher ?? ImmediateUiDispatcher.Instance;
        _osCultureProvider = osCultureProvider ?? (() => CultureInfo.CurrentUICulture);
        _currentLanguage = ResolveLanguage(string.Empty);
    }

    public string CurrentLanguage => _currentLanguage;

    public string ConfiguredLanguage => _configuredLanguage;

    public string this[string key] => GetString(key);

    public event EventHandler? LanguageChanged;

    public string GetString(string key)
    {
        IReadOnlyDictionary<string, string> table = _currentLanguage == "id"
            ? StringCatalog.Indonesian
            : StringCatalog.English;

        if (table.TryGetValue(key, out string? value))
        {
            return value;
        }

        if (StringCatalog.English.TryGetValue(key, out string? fallback))
        {
            return fallback;
        }

        return key;
    }

    public string Format(string key, params object[] args)
    {
        string template = GetString(key);
        return args.Length == 0 ? template : string.Format(AppCulture.For(_currentLanguage), template, args);
    }

    public void SetLanguage(string? languageCode)
    {
        string normalizedConfig = NormalizeConfigLanguage(languageCode);
        string resolved = ResolveLanguage(normalizedConfig);

        bool changed = !string.Equals(_configuredLanguage, normalizedConfig, StringComparison.Ordinal) ||
                       !string.Equals(_currentLanguage, resolved, StringComparison.Ordinal);

        if (!changed)
        {
            return;
        }

        _configuredLanguage = normalizedConfig;
        _currentLanguage = resolved;

        _dispatcher.TryEnqueue(() =>
        {
            OnPropertyChanged(nameof(ConfiguredLanguage));
            OnPropertyChanged(nameof(CurrentLanguage));
            OnPropertyChanged("Item[]");
            OnPropertyChanged(string.Empty);
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    public string ResolveLanguage(string? configuredLanguage)
    {
        string normalized = NormalizeConfigLanguage(configuredLanguage);
        if (normalized is "en" or "id")
        {
            return normalized;
        }

        CultureInfo osCulture = _osCultureProvider();
        string name = osCulture.Name;
        if (name.StartsWith("id", StringComparison.OrdinalIgnoreCase) ||
            osCulture.TwoLetterISOLanguageName.Equals("id", StringComparison.OrdinalIgnoreCase))
        {
            return "id";
        }

        return "en";
    }

    private static string NormalizeConfigLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return string.Empty;
        }

        string trimmed = code.Trim().ToLowerInvariant();
        if (trimmed is "id" || trimmed.StartsWith("id-", StringComparison.Ordinal))
        {
            return "id";
        }

        if (trimmed is "en" || trimmed.StartsWith("en-", StringComparison.Ordinal))
        {
            return "en";
        }

        return string.Empty;
    }
}
