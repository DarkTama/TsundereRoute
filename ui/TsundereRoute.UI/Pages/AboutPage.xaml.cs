using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.Storage.Pickers;
using TsundereRoute.UI.Core.Diagnostics;
using TsundereRoute.UI.Core.Updates;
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
        _services.Updates.Changed += OnUpdatesChanged;
        ApplyLocalizedText();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        if (_services is not null)
        {
            _services.Localizer.LanguageChanged -= OnLanguageChanged;
            _services.Updates.Changed -= OnUpdatesChanged;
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

        ProjectHeadingText.Text = loc["About.ProjectHeading"];
        ProjectDescriptionText.Text = loc["About.ProjectDescription"];
        SourceCodeLinkText.Text = loc["About.Link.SourceCode"];
        ReportIssueLinkText.Text = loc["About.Link.ReportIssue"];
        PrivacyPolicyLinkText.Text = loc["About.Link.Privacy"];
        DeveloperHeadingText.Text = loc["About.DeveloperHeading"];
        DeveloperDescriptionText.Text = loc["About.DeveloperDescription"];
        WebsiteLinkText.Text = loc["About.Link.Website"];
        GitHubProfileLinkText.Text = loc["About.Link.GitHubProfile"];
        AutomationProperties.SetName(SourceCodeLink, SourceCodeLinkText.Text);
        AutomationProperties.SetName(ReportIssueLink, ReportIssueLinkText.Text);
        AutomationProperties.SetName(PrivacyPolicyLink, PrivacyPolicyLinkText.Text);
        AutomationProperties.SetName(WebsiteLink, WebsiteLinkText.Text);
        AutomationProperties.SetName(GitHubProfileLink, GitHubProfileLinkText.Text);

        VersionValueText.Text = _services.Updates.CurrentVersion;

        UpdateHeadingText.Text = loc["Update.Heading"];
        CheckUpdateButton.Content = loc["Update.CheckButton"];
        AboutUpdateNowButton.Content = loc["Update.UpdateNow"];
        ReleaseNotesLink.Content = loc["Update.ReleaseNotes"];
        DiagnosticsHeadingText.Text = loc["Diagnostics.Heading"];
        DiagnosticsDescriptionText.Text = loc["Diagnostics.Description"];
        ExportDiagnosticsButton.Content = loc["Diagnostics.Export"];
        OpenLogFolderButton.Content = loc["Diagnostics.OpenLogs"];
        ShowUpdateState();
    }

    private void OnUpdatesChanged(object? sender, EventArgs e) => ShowUpdateState();

    private void ShowUpdateState()
    {
        if (_services is null)
        {
            return;
        }

        UpdateController updates = _services.Updates;
        bool busy = updates.Phase is UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.Installing;

        UpdateStatusText.Text = UpdateText.Status(updates, _services.Localizer);
        CheckUpdateButton.IsEnabled = !busy;
        UpdateProgressBar.Visibility = Show(updates.Phase == UpdatePhase.Downloading);
        UpdateProgressBar.Value = updates.Progress;
        AboutUpdateNowButton.Visibility = Show(updates.Available is not null);
        AboutUpdateNowButton.IsEnabled = !busy;
        ReleaseNotesLink.Visibility = Show(updates.Available is not null);
        if (updates.Available is { } release && Uri.TryCreate(release.NotesUrl, UriKind.Absolute, out Uri? notes) &&
            notes.Scheme == Uri.UriSchemeHttps)
        {
            ReleaseNotesLink.NavigateUri = notes;
        }

        static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CheckUpdateButton_Click(object sender, RoutedEventArgs e) => _ = _services?.Updates.CheckAsync();

    private void AboutUpdateNowButton_Click(object sender, RoutedEventArgs e) =>
        _ = _services?.Updates.DownloadAndInstallAsync();

    private async void ExportDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        ExportDiagnosticsButton.IsEnabled = false;
        try
        {
            // The Windows App SDK picker also works when the app runs elevated.
            FileSavePicker picker = new(XamlRoot.ContentIslandEnvironment.AppWindowId)
            {
                SuggestedFileName = $"TsundereRoute-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}",
                SuggestedStartLocation = PickerLocationId.Desktop
            };
            picker.FileTypeChoices.Add("ZIP", new List<string> { ".zip" });

            PickFileResult? target = await picker.PickSaveFileAsync();
            if (target is null)
            {
                return;
            }

            ShowDiagnosticsStatus(_services.Localizer["Diagnostics.Exporting"]);
            DiagnosticsExporter exporter = new(
                _services.ApiClient,
                _services.RuntimeInfoProvider,
                DiagnosticsSources.ForCurrentUser(_services.Updates.CurrentVersion));
            await exporter.ExportAsync(target.Path);
            ShowDiagnosticsStatus(_services.Localizer.Format("Diagnostics.Saved", target.Path));
        }
        catch (Exception ex)
        {
            ShowDiagnosticsStatus(_services.Localizer.Format("Diagnostics.Failed", ex.Message));
        }
        finally
        {
            ExportDiagnosticsButton.IsEnabled = true;
        }
    }

    private void OpenLogFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        string folder = DiagnosticsSources.DefaultServiceLogDirectory;
        try
        {
            if (!Directory.Exists(folder))
            {
                ShowLogFolderMessage(_services.Localizer.Format("Diagnostics.LogFolderMissing", folder));
                return;
            }

            // Opening a folder path hands it to Explorer.
            Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
            LogFolderInfoBar.IsOpen = false;
        }
        catch (Exception ex)
        {
            ShowLogFolderMessage(_services.Localizer.Format("Diagnostics.LogFolderFailed", ex.Message));
        }
    }

    private void ShowLogFolderMessage(string text)
    {
        LogFolderInfoBar.Message = text;
        LogFolderInfoBar.IsOpen = true;
    }

    private void ShowDiagnosticsStatus(string text)
        {
        DiagnosticsStatusText.Text = text;
        DiagnosticsStatusText.Visibility = Visibility.Visible;
    }
}
