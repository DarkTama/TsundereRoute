using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using TsundereRoute.UI.Core.Dashboard;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Helpers;
using TsundereRoute.UI.Services;

namespace TsundereRoute.UI.Pages;

public sealed class DashboardEventRow
{
    public string TimeText { get; init; } = string.Empty;
    public string SeverityGlyph { get; init; } = "\uE946";
    public Brush SeverityBrush { get; init; } = null!;
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

public sealed partial class DashboardPage : Page
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly EventListModel _eventListModel = new();
    private readonly ObservableCollection<DashboardEventRow> _eventRows = [];

    private AppServices? _services;
    private ModeController? _modeController;
    private SseClient? _eventsSseClient;
    private EngineStatus? _lastStatus;
    private CancellationTokenSource? _pageCts;
    private bool _isActionBusy;

    public DashboardPage()
    {
        InitializeComponent();
        EventsListView.ItemsSource = _eventRows;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _services = e.Parameter as AppServices ?? App.CurrentApp?.Services;
        if (_services is null)
        {
            return;
        }

        _pageCts = new CancellationTokenSource();
        _modeController = new ModeController(_services.ApiClient);

        _services.Localizer.LanguageChanged += OnLanguageChanged;
        _services.SummaryStore.PropertyChanged += OnSummaryPropertyChanged;

        StartEventsSse();
        RefreshAll();

        if (_services.SummaryStore.IsConnected)
        {
            _ = FetchFullStatusAsync();
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        if (_services is not null)
        {
            _services.Localizer.LanguageChanged -= OnLanguageChanged;
            _services.SummaryStore.PropertyChanged -= OnSummaryPropertyChanged;
        }

        StopEventsSse();

        _pageCts?.Cancel();
        _pageCts?.Dispose();
        _pageCts = null;
    }

    private void StartEventsSse()
    {
        if (_services is null)
        {
            return;
        }

        StopEventsSse();
        _eventsSseClient = _services.CreateSseClient("/api/events");
        _eventsSseClient.Connected += OnEventsSseConnected;
        _eventsSseClient.EventReceived += OnEventsSseReceived;
        _eventsSseClient.Start();
    }

    private void StopEventsSse()
    {
        if (_eventsSseClient is null)
        {
            return;
        }

        _eventsSseClient.Connected -= OnEventsSseConnected;
        _eventsSseClient.EventReceived -= OnEventsSseReceived;
        _eventsSseClient.Dispose();
        _eventsSseClient = null;
    }

    private void OnEventsSseConnected(object? sender, SseConnectedEventArgs e)
    {
        if (_services is null || !e.IsReconnect)
        {
            return;
        }

        _services.UiDispatcher.TryEnqueue(() => _ = FetchFullStatusAsync());
    }

    private void OnEventsSseReceived(object? sender, SseEvent e)
    {
        if (_services is null)
        {
            return;
        }

        EngineStatus? parsed = null;
        if (!string.IsNullOrWhiteSpace(e.Data))
        {
            try
            {
                parsed = JsonSerializer.Deserialize<EngineStatus>(e.Data, JsonOptions);
            }
            catch (JsonException)
            {
                parsed = null;
            }
        }

        _services.UiDispatcher.TryEnqueue(() =>
        {
            if (parsed is not null)
            {
                ApplyFullStatus(parsed);
            }
            else
            {
                _ = FetchFullStatusAsync();
            }
        });
    }

    private async Task FetchFullStatusAsync()
    {
        if (_services is null || _pageCts is null)
        {
            return;
        }

        try
        {
            EngineStatus status = await _services.ApiClient.GetStatusAsync(_pageCts.Token);
            ApplyFullStatus(status);
        }
        catch (OperationCanceledException)
        {
        }
        catch (BackendNotRunningException)
        {
        }
        catch (ApiException)
        {
        }
    }

    private void ApplyFullStatus(EngineStatus status)
    {
        _lastStatus = status;
        _eventListModel.Update(status.RecentEvents);
        RefreshAll();
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => RefreshAll();

    private void OnSummaryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        if (e.PropertyName == nameof(SummaryStore.IsConnected) && _services.SummaryStore.IsConnected)
        {
            _ = FetchFullStatusAsync();
        }
        else if (_services.SummaryStore.Summary?.Pending == true && _lastStatus?.PendingRecommendation is null)
        {
            _ = FetchFullStatusAsync();
        }

        RefreshAll();
    }

    private void RefreshAll()
    {
        if (_services is null)
        {
            return;
        }

        var loc = _services.Localizer;
        var store = _services.SummaryStore;
        SummarySnapshot? summary = store.Summary;
        bool isConnected = store.IsConnected;

        PageTitleText.Text = loc["Dashboard.Title"];
        RefreshButtonText.Text = loc["Dashboard.Refresh"];
        AutomationProperties.SetName(RefreshButton, loc["Dashboard.Refresh"]);
        OfflineSkeletonText.Text = loc["Dashboard.OfflineSkeleton"];

        HeroCaptionText.Text = loc["Dashboard.Hero.CarryingTraffic"];
        HeroLatencyLabelText.Text = loc["Dashboard.Latency"];
        ModeLabelText.Text = loc["Dashboard.Mode.Label"];
        ModeAutoButton.Content = loc["Dashboard.Mode.Auto"];
        ModePrimaryButton.Content = loc["Dashboard.Mode.Primary"];
        ModeSecondaryButton.Content = loc["Dashboard.Mode.Secondary"];

        LinksHeadingText.Text = loc["Dashboard.LinksHeading"];
        PrimaryRoleLabelText.Text = loc["Dashboard.PrimaryLink"];
        SecondaryRoleLabelText.Text = loc["Dashboard.SecondaryLink"];
        PrimaryLatencyLabelText.Text = loc["Dashboard.Link.LastLatency"];
        SecondaryLatencyLabelText.Text = loc["Dashboard.Link.LastLatency"];
        PrimaryGatewayLabelText.Text = loc["Dashboard.Link.Gateway"];
        SecondaryGatewayLabelText.Text = loc["Dashboard.Link.Gateway"];

        EventsHeadingText.Text = loc["Dashboard.Events.Heading"];
        ClearEventsButton.Content = loc["Dashboard.Events.Clear"];
        AutomationProperties.SetName(ClearEventsButton, loc["Dashboard.Events.Clear"]);
        EventsEmptyText.Text = loc["Dashboard.Events.Empty"];

        RefreshButton.IsEnabled = isConnected;

        if (summary is null)
        {
            OfflineSkeletonPanel.Visibility = Visibility.Visible;
            LiveContentPanel.Visibility = Visibility.Collapsed;
            RecommendationInfoBar.IsOpen = false;
            return;
        }

        OfflineSkeletonPanel.Visibility = Visibility.Collapsed;
        LiveContentPanel.Visibility = Visibility.Visible;
        LiveContentPanel.Opacity = isConnected ? 1.0 : 0.6;

        UpdateHeroSection(loc, summary);
        UpdateModeSection(summary, isConnected);
        UpdateRecommendationBanner(loc, summary, isConnected);
        UpdateLinkCards(loc, summary);
        UpdateEventsSection(isConnected);
    }

    private void UpdateHeroSection(Core.Localization.ILocalizer loc, SummarySnapshot summary)
    {
        bool isSecondary = string.Equals(summary.ActiveLink, ActiveLinkKind.Secondary, StringComparison.OrdinalIgnoreCase);
        bool isPrimary = string.Equals(summary.ActiveLink, ActiveLinkKind.Primary, StringComparison.OrdinalIgnoreCase);

        HeroLinkIcon.Glyph = isSecondary ? "\uE701" : isPrimary ? "\uE839" : "\uE7BA";

        string activeName = summary.ActiveLink.ToLowerInvariant() switch
        {
            ActiveLinkKind.Primary => string.IsNullOrWhiteSpace(summary.PrimaryName)
                ? loc["Dashboard.PrimaryLink"]
                : summary.PrimaryName,
            ActiveLinkKind.Secondary => string.IsNullOrWhiteSpace(summary.SecondaryName)
                ? loc["Dashboard.SecondaryLink"]
                : summary.SecondaryName,
            _ => loc["Dashboard.NoActiveLink"]
        };

        string activeState = summary.ActiveLink.ToLowerInvariant() switch
        {
            ActiveLinkKind.Primary => summary.PrimaryState,
            ActiveLinkKind.Secondary => summary.SecondaryState,
            _ => ProbeStateKind.Down
        };

        HeroAdapterNameText.Text = activeName;
        Brush stateBrush = StatusVisualHelper.GetStateBrush(activeState, isFailoverActive: isSecondary);
        HeroStateDot.Fill = stateBrush;
        HeroStateText.Text = StatusVisualHelper.GetLocalizedState(loc, activeState);
        HeroStateText.Foreground = stateBrush;

        if (!string.IsNullOrWhiteSpace(summary.ActiveSsid))
        {
            HeroSsidText.Text = summary.ActiveSsid;
            HeroSsidBadge.Visibility = Visibility.Visible;
        }
        else
        {
            HeroSsidText.Text = string.Empty;
            HeroSsidBadge.Visibility = Visibility.Collapsed;
        }

        string reason = DashboardFormatting.BuildFailoverReason(loc, summary);
        if (!string.IsNullOrWhiteSpace(reason))
        {
            HeroFailoverReasonText.Text = reason;
            HeroFailoverReasonText.Visibility = Visibility.Visible;
        }
        else
        {
            HeroFailoverReasonText.Text = string.Empty;
            HeroFailoverReasonText.Visibility = Visibility.Collapsed;
        }

        HeroLatencyValueText.Text = summary.LatencyMs > 0
            ? $"{summary.LatencyMs.ToString("0.0", CultureInfo.CurrentCulture)} {loc["Dashboard.LatencyUnit"]}"
            : loc["Dashboard.LatencyUnknown"];
    }

    private void UpdateModeSection(SummarySnapshot summary, bool isConnected)
    {
        if (_modeController is null)
        {
            return;
        }

        _modeController.SyncFromSummary(summary.Mode);

        bool pending = _modeController.IsPending;
        ModePendingRing.IsActive = pending;
        ModePendingRing.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;

        bool canInteract = isConnected && !pending;
        ModeAutoButton.IsEnabled = canInteract;
        ModePrimaryButton.IsEnabled = canInteract;
        ModeSecondaryButton.IsEnabled = canInteract;

        string activeMode = _modeController.CurrentMode;
        ModeAutoButton.IsChecked = string.Equals(activeMode, LinkMode.Auto, StringComparison.OrdinalIgnoreCase);
        ModePrimaryButton.IsChecked = string.Equals(activeMode, LinkMode.ForcePrimary, StringComparison.OrdinalIgnoreCase);
        ModeSecondaryButton.IsChecked = string.Equals(activeMode, LinkMode.ForceSecondary, StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateRecommendationBanner(Core.Localization.ILocalizer loc, SummarySnapshot summary, bool isConnected)
    {
        Recommendation? rec = _lastStatus?.PendingRecommendation;
        if (!summary.Pending || rec is null)
        {
            RecommendationInfoBar.IsOpen = false;
            return;
        }

        bool showPrimary = DashboardFormatting.ShouldShowPrimaryAction(summary.Mode, rec);
        if (!showPrimary && string.Equals(rec.Action, "switch_primary", StringComparison.OrdinalIgnoreCase))
        {
            RecommendationInfoBar.IsOpen = false;
            return;
        }

        RecommendationInfoBar.Severity = string.Equals(rec.Action, "switch_primary", StringComparison.OrdinalIgnoreCase)
            ? InfoBarSeverity.Informational
            : InfoBarSeverity.Warning;
        RecommendationInfoBar.Title = string.IsNullOrWhiteSpace(rec.Title)
            ? loc["Dashboard.PendingApproval"]
            : rec.Title;
        RecommendationInfoBar.Message = rec.Message;

        RecPrimaryActionButton.Visibility = showPrimary ? Visibility.Visible : Visibility.Collapsed;
        if (showPrimary)
        {
            RecPrimaryActionButton.Content = DashboardFormatting.GetPrimaryActionLabel(loc, rec);
        }

        RecIgnoreButton.Content = loc["Dashboard.Action.Ignore"];
        RecPrimaryActionButton.IsEnabled = isConnected && !_isActionBusy;
        RecIgnoreButton.IsEnabled = isConnected && !_isActionBusy;
        RecommendationInfoBar.IsOpen = true;
    }

    private void UpdateLinkCards(Core.Localization.ILocalizer loc, SummarySnapshot summary)
    {
        bool primaryActive = string.Equals(summary.ActiveLink, ActiveLinkKind.Primary, StringComparison.OrdinalIgnoreCase);
        bool secondaryActive = string.Equals(summary.ActiveLink, ActiveLinkKind.Secondary, StringComparison.OrdinalIgnoreCase);

        PrimaryNameText.Text = string.IsNullOrWhiteSpace(summary.PrimaryName)
            ? loc["Dashboard.PrimaryLink"]
            : summary.PrimaryName;
        PrimaryStateText.Text = StatusVisualHelper.GetLocalizedState(loc, summary.PrimaryState);
        PrimaryStateDot.Fill = StatusVisualHelper.GetStateBrush(summary.PrimaryState);
        PrimaryActiveBadgeText.Text = primaryActive ? loc["Dashboard.Link.ActiveBadge"] : loc["Dashboard.Link.StandbyBadge"];

        InterfaceStats? pStats = _lastStatus?.Primary;
        PrimaryLatencyValueText.Text = pStats is not null && pStats.LatencyMs > 0
            ? $"{pStats.LatencyMs.ToString("0.0", CultureInfo.CurrentCulture)} {loc["Dashboard.LatencyUnit"]}"
            : loc["Dashboard.LatencyUnknown"];
        PrimaryGatewayValueText.Text = !string.IsNullOrWhiteSpace(pStats?.GatewayIp)
            ? pStats.GatewayIp
            : loc["Dashboard.Link.GatewayUnknown"];

        SecondaryNameText.Text = string.IsNullOrWhiteSpace(summary.SecondaryName)
            ? loc["Dashboard.SecondaryLink"]
            : summary.SecondaryName;
        SecondaryStateText.Text = StatusVisualHelper.GetLocalizedState(loc, summary.SecondaryState);
        SecondaryStateDot.Fill = StatusVisualHelper.GetStateBrush(summary.SecondaryState, isFailoverActive: secondaryActive);
        SecondaryActiveBadgeText.Text = secondaryActive ? loc["Dashboard.Link.ActiveBadge"] : loc["Dashboard.Link.StandbyBadge"];

        InterfaceStats? sStats = _lastStatus?.Secondary;
        SecondaryLatencyValueText.Text = sStats is not null && sStats.LatencyMs > 0
            ? $"{sStats.LatencyMs.ToString("0.0", CultureInfo.CurrentCulture)} {loc["Dashboard.LatencyUnit"]}"
            : loc["Dashboard.LatencyUnknown"];
        SecondaryGatewayValueText.Text = !string.IsNullOrWhiteSpace(sStats?.GatewayIp)
            ? sStats.GatewayIp
            : loc["Dashboard.Link.GatewayUnknown"];
    }

    private void UpdateEventsSection(bool isConnected)
    {
        _eventRows.Clear();
        foreach (EngineEvent ev in _eventListModel.Events)
        {
            string level = ev.Level?.ToLowerInvariant() ?? "info";
            (string glyph, Brush brush) = level switch
            {
                "error" => ("\uEA39", StatusVisualHelper.GetStateBrush(ProbeStateKind.Down)),
                "warn" or "warning" => ("\uE7BA", StatusVisualHelper.GetStateBrush(ProbeStateKind.Degraded)),
                "success" => ("\uE73E", StatusVisualHelper.GetStateBrush(ProbeStateKind.Healthy)),
                _ => ("\uE946", (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"])
            };

            _eventRows.Add(new DashboardEventRow
            {
                TimeText = ev.Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture),
                SeverityGlyph = glyph,
                SeverityBrush = brush,
                Title = ev.Title,
                Message = ev.Message
            });
        }

        bool hasEvents = _eventRows.Count > 0;
        EventsEmptyText.Visibility = hasEvents ? Visibility.Collapsed : Visibility.Visible;
        EventsListView.Visibility = hasEvents ? Visibility.Visible : Visibility.Collapsed;
        ClearEventsButton.IsEnabled = isConnected && hasEvents;
    }

    private async void ModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null || _modeController is null || sender is not ToggleButton btn || btn.Tag is not string targetMode)
        {
            return;
        }

        if (string.Equals(_modeController.CurrentMode, targetMode, StringComparison.OrdinalIgnoreCase))
        {
            btn.IsChecked = true;
            return;
        }

        ActionErrorInfoBar.IsOpen = false;
        UpdateModeSection(_services.SummaryStore.Summary ?? new SummarySnapshot(), _services.SummaryStore.IsConnected);

        ModeChangeResult result = await _modeController.SetModeAsync(targetMode, _pageCts?.Token ?? CancellationToken.None);
        if (!result.Succeeded)
        {
            ActionErrorInfoBar.Title = _services.Localizer["Dashboard.Mode.ErrorTitle"];
            ActionErrorInfoBar.Message = result.ErrorMessage ?? string.Empty;
            ActionErrorInfoBar.IsOpen = true;
        }

        RefreshAll();
    }

    private async void RecPrimaryActionButton_Click(object sender, RoutedEventArgs e)
    {
        Recommendation? rec = _lastStatus?.PendingRecommendation;
        if (rec is null)
        {
            return;
        }

        await ExecuteRecommendationActionAsync(rec.Action, rec.Target);
    }

    private async void RecIgnoreButton_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteRecommendationActionAsync("ignore", null);
    }

    private async Task ExecuteRecommendationActionAsync(string cmd, string? ssid)
    {
        if (_services is null || _isActionBusy)
        {
            return;
        }

        _isActionBusy = true;
        ActionErrorInfoBar.IsOpen = false;
        RefreshAll();

        try
        {
            ActionResponse response = await _services.ApiClient.ExecuteActionAsync(
                cmd,
                ssid,
                _pageCts?.Token ?? CancellationToken.None);
            if (response.EngineStatus is not null)
            {
                ApplyFullStatus(response.EngineStatus);
            }
            else
            {
                await FetchFullStatusAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ActionErrorInfoBar.Title = _services.Localizer["Dashboard.Action.ErrorTitle"];
            ActionErrorInfoBar.Message = ex.Message;
            ActionErrorInfoBar.IsOpen = true;
        }
        finally
        {
            _isActionBusy = false;
            RefreshAll();
        }
    }

    private async void ClearEventsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        ActionErrorInfoBar.IsOpen = false;
        try
        {
            await _services.ApiClient.ClearEventsAsync(_pageCts?.Token ?? CancellationToken.None);
            _eventListModel.Clear();
            RefreshAll();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ActionErrorInfoBar.Title = _services.Localizer["Dashboard.Action.ErrorTitle"];
            ActionErrorInfoBar.Message = ex.Message;
            ActionErrorInfoBar.IsOpen = true;
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        _ = FetchFullStatusAsync();
    }
}
