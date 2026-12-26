using System.ComponentModel;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Updates;
using TsundereRoute.UI.Helpers;
using TsundereRoute.UI.Pages;
using TsundereRoute.UI.Services;
using Windows.Graphics;

namespace TsundereRoute.UI;

public sealed partial class MainWindow : Window
{
    private const int MinWindowWidth = 760;
    private const int MinWindowHeight = 520;
    private const int DefaultWindowWidth = 1040;
    private const int DefaultWindowHeight = 680;

    private static readonly IReadOnlyDictionary<string, Type> PageRoutes = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase)
    {
        ["dashboard"] = typeof(DashboardPage),
        ["pingtracer"] = typeof(PingTracerPage),
        ["traceroute"] = typeof(TraceroutePage),
        ["settings"] = typeof(SettingsPage),
        ["about"] = typeof(AboutPage)
    };

    private readonly AppServices _services;
    private string _currentPageKey = "dashboard";
    private bool _isPromptingNavigation;
    private bool _updateBannerDismissed;

    public MainWindow(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));

        InitializeComponent();

        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(AppIcon.Path);

        ConfigureWindowChromeAndBounds();
        ApplyLocalizedText();
        UpdateConnectionBanner();

        _services.Localizer.LanguageChanged += OnLanguageChanged;
        _services.SummaryStore.PropertyChanged += OnSummaryStorePropertyChanged;
        Closed += OnWindowClosed;
        _services.Updates.Changed += OnUpdatesChanged;

        // Pages created below render right away; later changes pause/resume them.
        _services.Activity.SetState(visible: true, minimized: false);
        VisibilityChanged += OnVisibilityChanged;
        AppWindow.Changed += OnAppWindowChanged;

        NavigateTo("dashboard");
    }

    /// <summary>Key of the page currently shown, so a re-created window can reopen on it.</summary>
    public string CurrentPageKey => _currentPageKey;

    private void OnVisibilityChanged(object sender, WindowVisibilityChangedEventArgs args) => UpdateActivity();

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPresenterChange || args.DidVisibilityChange)
        {
            UpdateActivity();
        }
    }

    private void UpdateActivity()
    {
        bool minimized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        _services.Activity.SetState(AppWindow.IsVisible, minimized);
    }

    public void NavigateTo(string pageKey)
    {
        string normalized = CommandLineOptions.NormalizePage(pageKey) ?? "dashboard";
        if (!PageRoutes.TryGetValue(normalized, out Type? pageType))
        {
            normalized = "dashboard";
            pageType = typeof(DashboardPage);
        }

        _currentPageKey = normalized;

        if (ContentFrame.CurrentSourcePageType != pageType)
        {
            ContentFrame.Navigate(pageType, _services);
        }

        SyncNavigationSelection(normalized);
        UpdateUpdateBanner();
    }

    private void OnUpdatesChanged(object? sender, EventArgs e) => UpdateUpdateBanner();

    private void UpdateUpdateBanner()
    {
        UpdateController updates = _services.Updates;
        bool onPage = _currentPageKey is "dashboard" or "about";
        if (updates.Available is null || !onPage || _updateBannerDismissed)
        {
            UpdateInfoBar.IsOpen = false;
            return;
        }

        UpdateInfoBar.Title = _services.Localizer["Update.Banner.Title"];
        UpdateInfoBar.Message = UpdateText.Status(updates, _services.Localizer);
        UpdateNowButton.Content = _services.Localizer["Update.UpdateNow"];
        UpdateNowButton.IsEnabled = updates.Phase is not (UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.Installing);
        UpdateInfoBar.IsOpen = true;
    }

    private void UpdateNowButton_Click(object sender, RoutedEventArgs e) =>
        _ = _services.Updates.DownloadAndInstallAsync();

    private void UpdateInfoBar_CloseButtonClick(InfoBar sender, object args) => _updateBannerDismissed = true;

    public void SaveBounds()
    {
        if (AppWindow is null)
        {
            return;
        }

        bool isMaximized = AppWindow.Presenter is OverlappedPresenter presenter &&
                           presenter.State == OverlappedPresenterState.Maximized;

        PointInt32 pos = AppWindow.Position;
        SizeInt32 size = AppWindow.Size;

        if (size.Width < MinWindowWidth || size.Height < MinWindowHeight)
        {
            return;
        }

        _services.WindowStateStore.Save(new WindowBoundsState
        {
            X = pos.X,
            Y = pos.Y,
            Width = size.Width,
            Height = size.Height,
            IsMaximized = isMaximized
        });
    }

    private void ConfigureWindowChromeAndBounds()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = MinWindowWidth;
            presenter.PreferredMinimumHeight = MinWindowHeight;
        }

        WindowBoundsState? saved = _services.WindowStateStore.Load();
        if (saved is not null && saved.Width >= MinWindowWidth && saved.Height >= MinWindowHeight)
        {
            RectInt32 requested = new(saved.X, saved.Y, saved.Width, saved.Height);
            RectInt32 clamped = ClampToWorkArea(requested);
            AppWindow.MoveAndResize(clamped);

            if (saved.IsMaximized && AppWindow.Presenter is OverlappedPresenter overlapped)
            {
                overlapped.Maximize();
            }
        }
        else
        {
            DisplayArea primary = DisplayArea.Primary;
            int width = Math.Min(DefaultWindowWidth, primary.WorkArea.Width);
            int height = Math.Min(DefaultWindowHeight, primary.WorkArea.Height);
            int x = primary.WorkArea.X + (primary.WorkArea.Width - width) / 2;
            int y = primary.WorkArea.Y + (primary.WorkArea.Height - height) / 2;
            AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        }
    }

    private static RectInt32 ClampToWorkArea(RectInt32 requested)
    {
        DisplayArea display = DisplayArea.GetFromRect(requested, DisplayAreaFallback.Primary);
        RectInt32 workArea = display.WorkArea;

        int width = Math.Clamp(requested.Width, MinWindowWidth, Math.Max(MinWindowWidth, workArea.Width));
        int height = Math.Clamp(requested.Height, MinWindowHeight, Math.Max(MinWindowHeight, workArea.Height));
        int maxX = workArea.X + Math.Max(0, workArea.Width - width);
        int maxY = workArea.Y + Math.Max(0, workArea.Height - height);
        int x = Math.Clamp(requested.X, workArea.X, maxX);
        int y = Math.Clamp(requested.Y, workArea.Y, maxY);

        return new RectInt32(x, y, width, height);
    }

    private void NavView_DisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args)
    {
        NavContentGrid.Margin = args.DisplayMode == NavigationViewDisplayMode.Minimal
            ? new Thickness(0, 40, 0, 0)
            : new Thickness(0);
    }

    private void SyncNavigationSelection(string pageKey)
    {
        object? targetItem = pageKey switch
        {
            "dashboard" => NavDashboardItem,
            "pingtracer" => NavPingTracerItem,
            "traceroute" => NavTracerouteItem,
            "about" => NavAboutItem,
            "settings" => NavView.SettingsItem,
            _ => NavDashboardItem
        };

        if (!ReferenceEquals(NavView.SelectedItem, targetItem))
        {
            NavView.SelectedItem = targetItem;
        }
    }

    private async void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_isPromptingNavigation)
        {
            return;
        }

        string? targetKey = args.IsSettingsSelected
            ? "settings"
            : (args.SelectedItemContainer as NavigationViewItem)?.Tag as string;

        if (string.IsNullOrEmpty(targetKey) ||
            string.Equals(_currentPageKey, targetKey, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (ContentFrame.Content is SettingsPage { HasUnsavedChanges: true })
        {
            _isPromptingNavigation = true;
            SyncNavigationSelection(_currentPageKey);
            try
            {
                bool leave = await ConfirmLeaveUnsavedAsync();
                if (!leave)
                {
                    return;
                }
            }
            finally
            {
                _isPromptingNavigation = false;
            }
        }

        NavigateTo(targetKey);
    }

    private async Task<bool> ConfirmLeaveUnsavedAsync()
    {
        var dialog = new ContentDialog
        {
            Title = _services.Localizer["Settings.LeaveDialog.Title"],
            Content = _services.Localizer["Settings.LeaveDialog.Message"],
            PrimaryButtonText = _services.Localizer["Settings.LeaveDialog.Leave"],
            CloseButtonText = _services.Localizer["Settings.LeaveDialog.Stay"],
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot
        };

        ContentDialogResult result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary;
    }

    private void RetryButton_Click(object sender, RoutedEventArgs e)
    {
        _services.SummaryStore.RetryNow();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        ApplyLocalizedText();
        UpdateConnectionBanner();
        UpdateUpdateBanner();
    }

    private void OnSummaryStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) ||
            e.PropertyName == nameof(SummaryStore.ConnectionState) ||
            e.PropertyName == nameof(SummaryStore.ShowConnectionBanner))
        {
            UpdateConnectionBanner();
        }
    }

    private void ApplyLocalizedText()
    {
        string appName = _services.Localizer["App.Name"];
        Title = appName;
        TitleBarText.Text = appName;

        NavDashboardItem.Content = _services.Localizer["Nav.Dashboard"];
        NavPingTracerItem.Content = _services.Localizer["Nav.PingTracer"];
        NavTracerouteItem.Content = _services.Localizer["Nav.Traceroute"];
        NavAboutItem.Content = _services.Localizer["Nav.About"];

        if (NavView.SettingsItem is NavigationViewItem settingsItem)
        {
            settingsItem.Content = _services.Localizer["Nav.Settings"];
        }

        RetryButton.Content = _services.Localizer["Banner.Retry"];
    }

    private void UpdateConnectionBanner()
    {
        ConnectionState state = _services.SummaryStore.ConnectionState;
        switch (state)
        {
            case ConnectionState.BackendNotRunning:
                ConnectionInfoBar.Severity = InfoBarSeverity.Warning;
                ConnectionInfoBar.Title = _services.Localizer["Banner.BackendNotRunning.Title"];
                ConnectionInfoBar.Message = _services.Localizer["Banner.BackendNotRunning.Message"];
                ConnectionInfoBar.IsOpen = true;
                break;

            case ConnectionState.Unauthorized:
                ConnectionInfoBar.Severity = InfoBarSeverity.Error;
                ConnectionInfoBar.Title = _services.Localizer["Banner.Unauthorized.Title"];
                ConnectionInfoBar.Message = _services.Localizer["Banner.Unauthorized.Message"];
                ConnectionInfoBar.IsOpen = true;
                break;

            default:
                ConnectionInfoBar.IsOpen = false;
                break;
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _services.Activity.SetState(visible: false, minimized: false);
        VisibilityChanged -= OnVisibilityChanged;
        AppWindow.Changed -= OnAppWindowChanged;

        // Leaving the page runs its own cleanup (SSE, timers, store handlers).
        // The Frame does not do that when its window closes.
        ContentFrame.Navigate(typeof(Page));
        ContentFrame.BackStack.Clear();
        ContentFrame.Content = null;

        _services.Updates.Changed -= OnUpdatesChanged;
        _services.Localizer.LanguageChanged -= OnLanguageChanged;
        _services.SummaryStore.PropertyChanged -= OnSummaryStorePropertyChanged;
        Closed -= OnWindowClosed;
    }
}
