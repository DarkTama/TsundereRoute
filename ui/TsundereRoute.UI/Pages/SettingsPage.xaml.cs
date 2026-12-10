using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TsundereRoute.UI.Services;

namespace TsundereRoute.UI.Pages;

public sealed partial class SettingsPage : Page
{
    private AppServices? _services;
    private bool _updatingSelection;

    public SettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _services = e.Parameter as AppServices ?? App.CurrentApp?.Services;
        if (_services is null)
        {
            return;
        }

        _services.Localizer.LanguageChanged += OnLanguageChanged;
        ApplyLocalizedText();
        SyncLanguageSelection();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        if (_services is not null)
        {
            _services.Localizer.LanguageChanged -= OnLanguageChanged;
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        ApplyLocalizedText();
        SyncLanguageSelection();
    }

    private void ApplyLocalizedText()
    {
        if (_services is null)
        {
            return;
        }

        var loc = _services.Localizer;
        PageTitleText.Text = loc["Settings.Title"];
        LanguageLabelText.Text = loc["Settings.LanguageLabel"];
        LangAutoItem.Content = loc["Settings.LanguageAuto"];
        LangEnItem.Content = loc["Settings.LanguageEnglish"];
        LangIdItem.Content = loc["Settings.LanguageIndonesian"];
        PlaceholderText.Text = loc["Settings.Placeholder"];
    }

    private void SyncLanguageSelection()
    {
        if (_services is null)
        {
            return;
        }

        _updatingSelection = true;
        try
        {
            LanguageComboBox.SelectedItem = _services.Localizer.ConfiguredLanguage switch
            {
                "en" => LangEnItem,
                "id" => LangIdItem,
                _ => LangAutoItem
            };
        }
        finally
        {
            _updatingSelection = false;
        }
    }

    private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingSelection || _services is null)
        {
            return;
        }

        if (LanguageComboBox.SelectedItem is ComboBoxItem item && item.Tag is string code)
        {
            _services.Localizer.SetLanguage(code);
        }
    }
}
