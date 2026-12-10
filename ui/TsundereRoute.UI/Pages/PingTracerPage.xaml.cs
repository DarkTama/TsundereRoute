using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TsundereRoute.UI.Services;

namespace TsundereRoute.UI.Pages;

public sealed partial class PingTracerPage : Page
{
    private AppServices? _services;

    public PingTracerPage()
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
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        if (_services is not null)
        {
            _services.Localizer.LanguageChanged -= OnLanguageChanged;
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => ApplyLocalizedText();

    private void ApplyLocalizedText()
    {
        if (_services is null)
        {
            return;
        }

        PageTitleText.Text = _services.Localizer["PingTracer.Title"];
        PlaceholderText.Text = _services.Localizer["PingTracer.Placeholder"];
    }
}
