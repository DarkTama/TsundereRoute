using System.Reflection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TsundereRoute.UI.Services;

namespace TsundereRoute.UI.Pages;

public sealed partial class AboutPage : Page
{
    private AppServices? _services;

    public AboutPage()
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

        var loc = _services.Localizer;
        PageTitleText.Text = loc["About.Title"];
        AppNameText.Text = loc["App.Name"];
        AppDescriptionText.Text = loc["App.Description"];
        VersionLabelText.Text = loc["About.VersionLabel"];
        RuntimeLabelText.Text = loc["About.RuntimeLabel"];
        RuntimeValueText.Text = loc["About.RuntimeValue"];

        LinksHeadingText.Text = loc["About.LinksHeading"];
        GitHubProjectLink.Content = loc["About.Link.GitHubProject"];
        PortfolioLink.Content = loc["About.Link.Portfolio"];
        GitHubProfileLink.Content = loc["About.Link.GitHubProfile"];
        ReportIssueLink.Content = loc["About.Link.ReportIssue"];

        string? version = _services.RuntimeInfoProvider.Current?.Version;
        if (string.IsNullOrWhiteSpace(version))
        {
            version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
        }

        VersionValueText.Text = version;
    }
}
