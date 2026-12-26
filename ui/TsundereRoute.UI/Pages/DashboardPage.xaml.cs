using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using TsundereRoute.UI.Core.Dashboard;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Rendering;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Helpers;
using TsundereRoute.UI.Services;

namespace TsundereRoute.UI.Pages;

public sealed class DashboardEventRow : ObservableObject
{
    public DashboardEventRow(string level)
    {
        Level = level;
    }

    private string _timeText = string.Empty;
    private string _severityGlyph = "\uE946";
    private Brush _severityBrush = null!;
    private string _title = string.Empty;
    private string _message = string.Empty;

    public string Level { get; set; }

    public string TimeText
    {
        get => _timeText;
        set => SetProperty(ref _timeText, value);
    }

    public string SeverityGlyph
    {
        get => _severityGlyph;
        set => SetProperty(ref _severityGlyph, value);
    }

    public Brush SeverityBrush
    {
        get => _severityBrush;
        set => SetProperty(ref _severityBrush, value);
    }

    public string Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public string Message
    {
        get => _message;
        set => SetProperty(ref _message, value);
    }
}

public sealed partial class DashboardPage : Page
{
    private const double HeroStackThreshold = 480.0;
    private const double ModeStackThreshold = 580.0;
    private const double LinksStackThreshold = 680.0;
    // At this page width the hero card and Recent events sit side by side.
    private const double WideLayoutThreshold = 1400.0;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly EventListModel _eventListModel = new();
    private readonly ObservableCollection<DashboardEventRow> _eventRows = [];
    private readonly ObservableCollection<HistoryRowViewModel> _todayHistoryRows = [];
    private readonly ObservableCollection<HistoryRowViewModel> _sevenDayHistoryRows = [];

    private AppServices? _services;
    private DeferredRender? _deferredRefresh;
    private ModeController? _modeController;
    private SseClient? _eventsSseClient;
    private DispatcherQueueTimer? _historyTimer;
    private EngineStatus? _lastStatus;
    private CancellationTokenSource? _pageCts;
    private bool _isActionBusy;
    private bool _isFetchingStatus;
    private bool _isFetchingHistory;
    private DateTimeOffset _lastHistoryFetch;
    private bool _fetchedPendingStatus;

    private bool? _isHeroStacked;
    private bool? _isModeStacked;
    private bool? _isLinksStacked;
    private bool _isWifiOnly;
    private bool? _isWideLayout;

    public DashboardPage()
    {
        InitializeComponent();
        _eventListModel.Events.CollectionChanged += OnEventModelCollectionChanged;
        EventsListView.ItemsSource = _eventRows;
        TodayHistoryItems.ItemsSource = _todayHistoryRows;
        SevenDayHistoryItems.ItemsSource = _sevenDayHistoryRows;
        ActualThemeChanged += (_, _) => RefreshEventRowBrushes();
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
        UiActivity activity = _services.Activity;
        _deferredRefresh = new DeferredRender(() => activity.IsActive, ApplyBufferedState);
        activity.Changed += OnActivityChanged;

        ApplyLocalizedText();
        StartEventsSse();
        StartHistoryTimer();
        RefreshDynamicState();
        UpdateResponsiveLayout(ActualWidth);

        if (_services.SummaryStore.IsConnected)
        {
            _ = FetchFullStatusAsync();
            _ = FetchHistoryAsync(force: true);
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        if (_services is not null)
        {
            _services.Localizer.LanguageChanged -= OnLanguageChanged;
            _services.SummaryStore.PropertyChanged -= OnSummaryPropertyChanged;
            _services.Activity.Changed -= OnActivityChanged;
        }

        _deferredRefresh = null;
        StopHistoryTimer();
        StopEventsSse();

        _pageCts?.Cancel();
        _pageCts?.Dispose();
        _pageCts = null;
    }

    private void OnActivityChanged(object? sender, bool active)
    {
        if (active)
        {
            _deferredRefresh?.Resume();
            if (_services?.SummaryStore.IsConnected == true)
            {
                _ = FetchFullStatusAsync();
                _ = FetchHistoryAsync(force: true);
            }
        }
    }

    // Renders the latest buffered status/summary once the window is shown again.
    private void ApplyBufferedState()
    {
        if (_lastStatus is not null)
        {
            _eventListModel.Update(_lastStatus.RecentEvents);
        }

        RefreshDynamicState();
    }

    private bool IsUiActive => _services?.Activity.IsActive ?? true;

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width);
    }

    private void UpdateResponsiveLayout(double width)
    {
        if (width <= 0)
        {
            return;
        }

        bool stackHero = width < HeroStackThreshold;
        if (_isHeroStacked != stackHero)
        {
            _isHeroStacked = stackHero;
            if (stackHero)
            {
                HeroLatencyColumn.Width = new GridLength(0);
                Grid.SetRow(HeroLatencyPanel, 1);
                Grid.SetColumn(HeroLatencyPanel, 0);
                HeroLatencyPanel.HorizontalAlignment = HorizontalAlignment.Left;
                HeroLatencyValueText.HorizontalAlignment = HorizontalAlignment.Left;
                HeroLatencyLabelText.HorizontalAlignment = HorizontalAlignment.Left;
            }
            else
            {
                HeroLatencyColumn.Width = GridLength.Auto;
                Grid.SetRow(HeroLatencyPanel, 0);
                Grid.SetColumn(HeroLatencyPanel, 1);
                HeroLatencyPanel.HorizontalAlignment = HorizontalAlignment.Right;
                HeroLatencyValueText.HorizontalAlignment = HorizontalAlignment.Right;
                HeroLatencyLabelText.HorizontalAlignment = HorizontalAlignment.Right;
            }
        }

        bool stackMode = width < ModeStackThreshold;
        if (_isModeStacked != stackMode)
        {
            _isModeStacked = stackMode;
            if (stackMode)
            {
                Grid.SetRow(ModeButtonsContainer, 1);
                Grid.SetColumn(ModeButtonsContainer, 0);
                Grid.SetColumnSpan(ModeButtonsContainer, 2);
                ModeButtonsContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            else
            {
                Grid.SetRow(ModeButtonsContainer, 0);
                Grid.SetColumn(ModeButtonsContainer, 1);
                Grid.SetColumnSpan(ModeButtonsContainer, 1);
                ModeButtonsContainer.HorizontalAlignment = HorizontalAlignment.Right;
            }
        }

        bool stackLinks = width < LinksStackThreshold;
        if (_isLinksStacked != stackLinks)
        {
            _isLinksStacked = stackLinks;
            PlaceSecondaryLinkCard();
        }

        bool wide = width >= WideLayoutThreshold;
        if (_isWideLayout != wide)
        {
            _isWideLayout = wide;
            if (wide)
            {
                // Move the events card up beside the hero card first, then drop the row it left.
                LiveContentPanel.ColumnSpacing = 16;
                LiveSecondColumn.Width = new GridLength(1, GridUnitType.Star);
                Grid.SetColumnSpan(HeroCard, 1);
                Grid.SetRow(EventsCard, 0);
                Grid.SetColumn(EventsCard, 1);
                Grid.SetColumnSpan(EventsCard, 1);
                LiveContentPanel.RowDefinitions.Remove(LiveEventsRow);
            }
            else
            {
                // Put the row back before moving the events card into it.
                if (!LiveContentPanel.RowDefinitions.Contains(LiveEventsRow))
                {
                    LiveContentPanel.RowDefinitions.Add(LiveEventsRow);
                }

                LiveContentPanel.ColumnSpacing = 0;
                LiveSecondColumn.Width = new GridLength(0);
                Grid.SetColumnSpan(HeroCard, 2);
                Grid.SetRow(EventsCard, 3);
                Grid.SetColumn(EventsCard, 0);
                Grid.SetColumnSpan(EventsCard, 2);
            }
        }
    }

    private void PlaceSecondaryLinkCard()
    {
        bool stacked = _isLinksStacked == true;
        LinksSecondColumn.Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(SecondaryLinkCard, stacked && !_isWifiOnly ? 1 : 0);
        Grid.SetColumn(SecondaryLinkCard, stacked || _isWifiOnly ? 0 : 1);
        Grid.SetColumnSpan(SecondaryLinkCard, _isWifiOnly ? 2 : 1);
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
        if (_services is null || _pageCts is null || _isFetchingStatus)
        {
            return;
        }

        _isFetchingStatus = true;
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
        finally
        {
            _isFetchingStatus = false;
        }
    }

    private void ApplyFullStatus(EngineStatus status)
    {
        _lastStatus = status;
        _fetchedPendingStatus = status.PendingRecommendation is not null;
        if (_deferredRefresh is null)
        {
            _eventListModel.Update(status.RecentEvents);
            RefreshDynamicState();
            return;
        }

        _deferredRefresh.Request();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        ApplyLocalizedText();
        RefreshDynamicState();
    }

    private void OnSummaryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        bool isPending = _services.SummaryStore.Summary?.Pending == true;
        if (!isPending)
        {
            _fetchedPendingStatus = false;
        }

        if (!IsUiActive)
        {
            // Hidden or minimized: nothing to draw or fetch; resuming re-renders and refetches.
            _deferredRefresh?.Request();
            return;
        }

        if (e.PropertyName == nameof(SummaryStore.IsConnected) && _services.SummaryStore.IsConnected)
        {
            _ = FetchFullStatusAsync();
            _ = FetchHistoryAsync(force: true);
        }
        else if (isPending && _lastStatus?.PendingRecommendation is null && !_fetchedPendingStatus)
        {
            _fetchedPendingStatus = true;
            _ = FetchFullStatusAsync();
        }

        if (e.PropertyName == nameof(SummaryStore.Summary) && _services.SummaryStore.IsConnected)
        {
            _ = FetchHistoryAsync(force: false);
        }

        RefreshDynamicState();
    }

    private void ApplyLocalizedText()
    {
        if (_services is null)
        {
            return;
        }

        var loc = _services.Localizer;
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

        TodayHistoryHeadingText.Text = loc["Dashboard.History.TodayTitle"];
        TodayColLinkText.Text = loc["Dashboard.History.Col.Link"];
        TodayColFailoversText.Text = loc["Dashboard.History.Failovers"];
        TodayColDowntimeText.Text = loc["Dashboard.History.Downtime"];
        TodayColRtoText.Text = loc["Dashboard.History.RtoCount"];
        TodayHistoryEmptyText.Text = loc["Dashboard.History.NoLinks"];

        SevenDayHistoryHeadingText.Text = loc["Dashboard.History.SevenDayTitle"];
        SevenDayColDateText.Text = loc["Dashboard.History.Col.Date"];
        SevenDayColLinkText.Text = loc["Dashboard.History.Col.Link"];
        SevenDayColFailoversText.Text = loc["Dashboard.History.Col.Failovers"];
        SevenDayColDowntimeText.Text = loc["Dashboard.History.Col.Downtime"];
        SevenDayColRtoText.Text = loc["Dashboard.History.Col.Rto"];
    }

    private void RefreshDynamicState()
    {
        if (_services is null)
        {
            return;
        }

        var loc = _services.Localizer;
        var store = _services.SummaryStore;
        SummarySnapshot? summary = store.Summary;
        bool isConnected = store.IsConnected;

        RefreshButton.IsEnabled = isConnected;

        if (summary is null)
        {
            OfflineSkeletonPanel.Visibility = Visibility.Visible;
            LiveContentPanel.Visibility = Visibility.Collapsed;
            OutageHistorySection.Visibility = Visibility.Collapsed;
            RecommendationInfoBar.IsOpen = false;
            return;
        }

        OfflineSkeletonPanel.Visibility = Visibility.Collapsed;
        LiveContentPanel.Visibility = Visibility.Visible;
        LiveContentPanel.Opacity = isConnected ? 1.0 : 0.6;
        OutageHistorySection.Visibility = Visibility.Visible;
        OutageHistorySection.Opacity = isConnected ? 1.0 : 0.6;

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
        Brush stateBrush = StatusVisualHelper.GetStateBrush(activeState, isFailoverActive: isSecondary && !summary.WifiOnly);
        HeroStateDot.Fill = stateBrush;
        HeroStateText.Text = StatusVisualHelper.GetLocalizedState(loc, activeState);
        HeroStateText.Foreground = stateBrush;

        HeroQuoteText.Text = summary.Quote;
        HeroQuoteText.Visibility = string.IsNullOrWhiteSpace(summary.Quote)
            ? Visibility.Collapsed
            : Visibility.Visible;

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
            ? $"{summary.LatencyMs.ToString("0.0", AppCulture.For(loc))} {loc["Dashboard.LatencyUnit"]}"
            : loc["Dashboard.LatencyUnknown"];

        InterfaceStats? activeStats = DashboardFormatting.GetActiveLinkStats(summary, _lastStatus);
        UpdateVpnBadge(HeroVpnBadge, HeroVpnText, activeStats, loc);
        HeroLatencyLabelText.Text = DashboardFormatting.GetHeroLatencyLabel(loc, activeStats);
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

        _isWifiOnly = summary.WifiOnly;
        Visibility primaryVisibility = _isWifiOnly ? Visibility.Collapsed : Visibility.Visible;
        PrimaryLinkCard.Visibility = primaryVisibility;
        ModeSectionCard.Visibility = primaryVisibility;
        SecondaryRoleLabelText.Text = loc[_isWifiOnly ? "Dashboard.WifiLink" : "Dashboard.SecondaryLink"];
        PlaceSecondaryLinkCard();

        PrimaryNameText.Text = string.IsNullOrWhiteSpace(summary.PrimaryName)
            ? loc["Dashboard.PrimaryLink"]
            : summary.PrimaryName;
        PrimaryStateText.Text = StatusVisualHelper.GetLocalizedState(loc, summary.PrimaryState);
        PrimaryStateDot.Fill = StatusVisualHelper.GetStateBrush(summary.PrimaryState);
        PrimaryActiveBadgeText.Text = primaryActive ? loc["Dashboard.Link.ActiveBadge"] : loc["Dashboard.Link.StandbyBadge"];

        InterfaceStats? pStats = _lastStatus?.Primary;
        PrimaryLatencyLabelText.Text = DashboardFormatting.GetLinkLatencyLabel(loc, pStats);
        PrimaryLatencyValueText.Text = pStats is not null && pStats.LatencyMs > 0
            ? $"{pStats.LatencyMs.ToString("0.0", AppCulture.For(loc))} {loc["Dashboard.LatencyUnit"]}"
            : loc["Dashboard.LatencyUnknown"];
        PrimaryGatewayValueText.Text = !string.IsNullOrWhiteSpace(pStats?.GatewayIp)
            ? pStats.GatewayIp
            : loc["Dashboard.Link.GatewayUnknown"];
        UpdateVpnBadge(PrimaryVpnBadge, PrimaryVpnText, pStats, loc);

        SecondaryNameText.Text = string.IsNullOrWhiteSpace(summary.SecondaryName)
            ? loc["Dashboard.SecondaryLink"]
            : summary.SecondaryName;
        SecondaryStateText.Text = StatusVisualHelper.GetLocalizedState(loc, summary.SecondaryState);
        SecondaryStateDot.Fill = StatusVisualHelper.GetStateBrush(summary.SecondaryState, isFailoverActive: secondaryActive && !summary.WifiOnly);
        SecondaryActiveBadgeText.Text = secondaryActive ? loc["Dashboard.Link.ActiveBadge"] : loc["Dashboard.Link.StandbyBadge"];

        InterfaceStats? sStats = _lastStatus?.Secondary;
        SecondaryLatencyLabelText.Text = DashboardFormatting.GetLinkLatencyLabel(loc, sStats);
        SecondaryLatencyValueText.Text = sStats is not null && sStats.LatencyMs > 0
            ? $"{sStats.LatencyMs.ToString("0.0", AppCulture.For(loc))} {loc["Dashboard.LatencyUnit"]}"
            : loc["Dashboard.LatencyUnknown"];
        SecondaryGatewayValueText.Text = !string.IsNullOrWhiteSpace(sStats?.GatewayIp)
            ? sStats.GatewayIp
            : loc["Dashboard.Link.GatewayUnknown"];
        UpdateVpnBadge(SecondaryVpnBadge, SecondaryVpnText, sStats, loc);
    }

    private static void UpdateVpnBadge(Border badge, TextBlock textBlock, InterfaceStats? stats, Core.Localization.ILocalizer loc)
    {
        if (DashboardFormatting.ShouldShowVpnBadge(stats))
        {
            textBlock.Text = DashboardFormatting.GetVpnBadgeText(loc, stats);
            ToolTipService.SetToolTip(badge, DashboardFormatting.GetVpnTooltipText(loc, stats));
            badge.Visibility = Visibility.Visible;
        }
        else
        {
            textBlock.Text = string.Empty;
            ToolTipService.SetToolTip(badge, null);
            badge.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateEventsSection(bool isConnected)
    {
        bool hasEvents = _eventRows.Count > 0;
        EventsEmptyText.Visibility = hasEvents ? Visibility.Collapsed : Visibility.Visible;
        EventsListView.Visibility = hasEvents ? Visibility.Visible : Visibility.Collapsed;
        ClearEventsButton.IsEnabled = isConnected && hasEvents;
    }

    private void OnEventModelCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewItems is not null:
                for (int i = 0; i < e.NewItems.Count; i++)
                {
                    if (e.NewItems[i] is EngineEvent ev)
                    {
                        _eventRows.Insert(e.NewStartingIndex + i, CreateEventRow(ev));
                    }
                }

                break;

            case NotifyCollectionChangedAction.Remove when e.OldItems is not null:
                for (int i = 0; i < e.OldItems.Count; i++)
                {
                    if (e.OldStartingIndex >= 0 && e.OldStartingIndex < _eventRows.Count)
                    {
                        _eventRows.RemoveAt(e.OldStartingIndex);
                    }
                }

                break;

            case NotifyCollectionChangedAction.Move when e.OldStartingIndex >= 0 && e.NewStartingIndex >= 0:
                _eventRows.Move(e.OldStartingIndex, e.NewStartingIndex);
                break;

            case NotifyCollectionChangedAction.Replace when e.NewItems is not null && e.NewItems.Count > 0:
                if (e.NewStartingIndex >= 0 &&
                    e.NewStartingIndex < _eventRows.Count &&
                    e.NewItems[0] is EngineEvent updated)
                {
                    ApplyEventToRow(_eventRows[e.NewStartingIndex], updated);
                }

                break;

            case NotifyCollectionChangedAction.Reset:
                _eventRows.Clear();
                foreach (EngineEvent ev in _eventListModel.Events)
                {
                    _eventRows.Add(CreateEventRow(ev));
                }

                break;
        }
    }

    private void RefreshEventRowBrushes()
    {
        foreach (DashboardEventRow row in _eventRows)
        {
            (_, Brush brush) = ResolveSeverityVisual(row.Level);
            row.SeverityBrush = brush;
        }
    }

    private static DashboardEventRow CreateEventRow(EngineEvent ev)
    {
        DashboardEventRow row = new(ev.Level ?? "info");
        ApplyEventToRow(row, ev);
        return row;
    }

    private static void ApplyEventToRow(DashboardEventRow row, EngineEvent ev)
    {
        string level = ev.Level ?? "info";
        (string glyph, Brush brush) = ResolveSeverityVisual(level);
        row.Level = level;
        row.TimeText = ev.Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
        row.SeverityGlyph = glyph;
        row.SeverityBrush = brush;
        row.Title = ev.Title;
        row.Message = ev.Message;
    }

    private static (string Glyph, Brush Brush) ResolveSeverityVisual(string? level)
    {
        return (level?.ToLowerInvariant() ?? "info") switch
        {
            "error" => ("\uEA39", StatusVisualHelper.GetStateBrush(ProbeStateKind.Down)),
            "warn" or "warning" => ("\uE7BA", StatusVisualHelper.GetStateBrush(ProbeStateKind.Degraded)),
            "success" => ("\uE73E", StatusVisualHelper.GetStateBrush(ProbeStateKind.Healthy)),
            _ => ("\uE946", (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"])
        };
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

        RefreshDynamicState();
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
        RefreshDynamicState();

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
            RefreshDynamicState();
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
            RefreshDynamicState();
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
        _ = FetchHistoryAsync(force: true);
    }

    private void StartHistoryTimer()
    {
        StopHistoryTimer();
        _historyTimer = DispatcherQueue.CreateTimer();
        _historyTimer.Interval = TimeSpan.FromSeconds(30);
        _historyTimer.Tick += (_, _) =>
        {
            if (IsUiActive && _services?.SummaryStore.IsConnected == true)
            {
                _ = FetchHistoryAsync(force: true);
            }
        };
        _historyTimer.Start();
    }

    private void StopHistoryTimer()
    {
        if (_historyTimer is null)
        {
            return;
        }

        _historyTimer.Stop();
        _historyTimer = null;
    }

    private async Task FetchHistoryAsync(bool force)
    {
        if (_services is null || _pageCts is null || _isFetchingHistory)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (!force && now - _lastHistoryFetch < TimeSpan.FromSeconds(5))
        {
            return;
        }

        _isFetchingHistory = true;
        try
        {
            HistoryResponse resp = await _services.ApiClient.GetHistoryAsync(7, _pageCts.Token);
            _lastHistoryFetch = DateTimeOffset.UtcNow;
            ApplyHistory(resp);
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
        finally
        {
            _isFetchingHistory = false;
        }
    }

    private void ApplyHistory(HistoryResponse resp)
    {
        _todayHistoryRows.Clear();
        _sevenDayHistoryRows.Clear();

        bool hidePrimaryToday = _isWifiOnly || string.IsNullOrWhiteSpace(resp.PrimaryName);
        if (resp.History.Count > 0)
        {
            HistoryDay today = resp.History[0];
            foreach (HistoryLinkEntry link in today.Links)
            {
                if (string.IsNullOrWhiteSpace(link.Name))
                {
                    continue;
                }
                if (hidePrimaryToday && string.Equals(link.Role, "primary", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                _todayHistoryRows.Add(new HistoryRowViewModel(
                    today.Date,
                    link.Name,
                    link.Failovers.ToString(CultureInfo.InvariantCulture),
                    DashboardFormatting.FormatDowntime(link.DowntimeSec),
                    link.RtoCount.ToString(CultureInfo.InvariantCulture)));
            }
        }

        TodayHistoryEmptyText.Visibility = _todayHistoryRows.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        foreach (HistoryDay day in resp.History)
        {
            foreach (HistoryLinkEntry link in day.Links)
            {
                if (string.IsNullOrWhiteSpace(link.Name))
                {
                    continue;
                }

                _sevenDayHistoryRows.Add(new HistoryRowViewModel(
                    day.Date,
                    link.Name,
                    link.Failovers.ToString(CultureInfo.InvariantCulture),
                    DashboardFormatting.FormatDowntime(link.DowntimeSec),
                    link.RtoCount.ToString(CultureInfo.InvariantCulture)));
            }
        }
    }

    private sealed record HistoryRowViewModel(
        string DateText,
        string LinkName,
        string FailoversText,
        string DowntimeText,
        string RtoText);
}
