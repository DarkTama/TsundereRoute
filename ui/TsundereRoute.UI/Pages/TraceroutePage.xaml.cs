using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.PingTracer;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Traceroute;
using TsundereRoute.UI.Core.Updates;
using TsundereRoute.UI.Helpers;
using TsundereRoute.UI.Pages.Traceroute;
using TsundereRoute.UI.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;

namespace TsundereRoute.UI.Pages;

public sealed partial class TraceroutePage : Page
{
    private const double HeaderStackThreshold = 780.0;
    private const double ControlsStackThreshold = 540.0;
    private const double SideBySideThreshold = 900.0;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly List<CheckBox> _adapterCheckBoxes = [];

    private AppServices? _services;
    private SseClient? _streamSseClient;
    private CancellationTokenSource? _pageCts;
    private TraceStatus? _currentStatus;
    private bool _tsundereQuotes = true;
    private bool? _isHeaderStacked;
    private bool? _isControlsStacked;
    private bool _isWideSessionsLayout;
    private bool _isBusy;

    public TraceroutePage()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => RenderSessions();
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
        _services.Localizer.LanguageChanged += OnLanguageChanged;
        _services.SummaryStore.PropertyChanged += OnSummaryStorePropertyChanged;

        LoadSavedState();
        _services.TracerouteHandoff.Requested += OnTracerouteHandoffRequested;
        ApplyHandoffHost(_services.TracerouteHandoff.TakePending());
        ApplyLocalizedText();
        UpdateControlsState();
        UpdateResponsiveLayout(ActualWidth);
        StartStreamSse();

        if (_services.SummaryStore.IsConnected)
        {
            _ = LoadInitialDataAsync();
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        if (_services is not null)
        {
            _services.Localizer.LanguageChanged -= OnLanguageChanged;
            _services.SummaryStore.PropertyChanged -= OnSummaryStorePropertyChanged;
            _services.TracerouteHandoff.Requested -= OnTracerouteHandoffRequested;

            if (_currentStatus?.Running == true)
            {
                IApiClient apiClient = _services.ApiClient;
                _ = StopTraceOnLeaveAsync(apiClient);
            }
        }

        StopStreamSse();

        _pageCts?.Cancel();
        _pageCts?.Dispose();
        _pageCts = null;
    }

    /// <summary>A host handed over from the widget while this page is open.</summary>
    private void OnTracerouteHandoffRequested(object? sender, string host)
    {
        ApplyHandoffHost(_services?.TracerouteHandoff.TakePending());
    }

    /// <summary>Prefills the target box with the handed-over host; it does not start a trace.</summary>
    private void ApplyHandoffHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || _isBusy || _currentStatus?.Running == true)
        {
            return;
        }

        TargetTextBox.Text = host;
    }

    private static async Task StopTraceOnLeaveAsync(IApiClient apiClient)
    {
        try
        {
            await apiClient.StopTraceAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Best-effort stop on navigation; backend auto-stops after 60s without subscribers.
        }
    }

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

        bool stackHeader = width < HeaderStackThreshold;
        if (_isHeaderStacked != stackHeader)
        {
            _isHeaderStacked = stackHeader;
            if (stackHeader)
            {
                HeaderActionsColumn.Width = new GridLength(0);
                Grid.SetRow(HeaderActionsPanel, 1);
                Grid.SetColumn(HeaderActionsPanel, 0);
                HeaderActionsPanel.HorizontalAlignment = HorizontalAlignment.Left;
            }
            else
            {
                HeaderActionsColumn.Width = GridLength.Auto;
                Grid.SetRow(HeaderActionsPanel, 0);
                Grid.SetColumn(HeaderActionsPanel, 1);
                HeaderActionsPanel.HorizontalAlignment = HorizontalAlignment.Right;
            }
        }

        bool stackControls = width < ControlsStackThreshold;
        if (_isControlsStacked != stackControls)
        {
            _isControlsStacked = stackControls;
            if (stackControls)
            {
                MaxHopsColumn.Width = new GridLength(0);
                Grid.SetRow(MaxHopsGroup, 1);
                Grid.SetColumn(MaxHopsGroup, 0);
            }
            else
            {
                MaxHopsColumn.Width = GridLength.Auto;
                Grid.SetRow(MaxHopsGroup, 0);
                Grid.SetColumn(MaxHopsGroup, 1);
            }
        }

        bool wideSessions = width >= SideBySideThreshold;
        if (_isWideSessionsLayout != wideSessions)
        {
            _isWideSessionsLayout = wideSessions;
            RenderSessions();
        }
    }

    private void LoadSavedState()
    {
        if (_services is null)
        {
            return;
        }

        TracerouteState saved = _services.WindowStateStore.LoadTracerouteState();
        MaxHopsNumberBox.Value = Math.Clamp(saved.MaxHops, 1, 64);
        if (string.IsNullOrWhiteSpace(TargetTextBox.Text) && saved.RecentTargets.Count > 0)
        {
            TargetTextBox.Text = saved.RecentTargets[0];
        }
        RenderRecentTargets(saved.RecentTargets);
    }

    private void RenderRecentTargets(IReadOnlyList<string> recentTargets)
    {
        RecentTargetsWrap.Children.Clear();
        if (recentTargets.Count == 0)
        {
            RecentTargetsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        RecentTargetsPanel.Visibility = Visibility.Visible;
        foreach (string target in recentTargets)
        {
            Button chip = new()
            {
                Content = target,
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 12
            };
            chip.Click += (_, _) => TargetTextBox.Text = target;
            RecentTargetsWrap.Children.Add(chip);
        }
    }

    private void StartStreamSse()
    {
        if (_services is null)
        {
            return;
        }

        StopStreamSse();
        _streamSseClient = _services.CreateSseClient("/api/trace/stream");
        _streamSseClient.Connected += OnStreamConnected;
        _streamSseClient.EventReceived += OnStreamEventReceived;
        _streamSseClient.Start();
    }

    private void StopStreamSse()
    {
        if (_streamSseClient is null)
        {
            return;
        }

        _streamSseClient.Connected -= OnStreamConnected;
        _streamSseClient.EventReceived -= OnStreamEventReceived;
        _streamSseClient.Dispose();
        _streamSseClient = null;
    }

    private void OnStreamConnected(object? sender, SseConnectedEventArgs e)
    {
        if (_services is null || !e.IsReconnect)
        {
            return;
        }

        _services.UiDispatcher.TryEnqueue(() => _ = LoadInitialDataAsync());
    }

    private void OnStreamEventReceived(object? sender, SseEvent e)
    {
        if (_services is null || string.IsNullOrWhiteSpace(e.Data))
        {
            return;
        }

        TraceStatus? status = null;
        try
        {
            status = JsonSerializer.Deserialize<TraceStatus>(e.Data, JsonOptions);
        }
        catch (JsonException)
        {
            return;
        }

        if (status is null)
        {
            return;
        }

        _services.UiDispatcher.TryEnqueue(() => ApplyStatus(status));
    }

    private async Task LoadInitialDataAsync()
    {
        if (_services is null || _pageCts is null)
        {
            return;
        }

        CancellationToken ct = _pageCts.Token;
        try
        {
            Task<AppConfig> cfgTask = _services.ApiClient.GetConfigAsync(ct);
            Task<IReadOnlyList<AdapterInfo>> adaptersTask = _services.ApiClient.GetAdaptersAsync(ct);
            Task<TraceStatus> statusTask = _services.ApiClient.GetTraceStatusAsync(ct);

            await Task.WhenAll(cfgTask, adaptersTask, statusTask);

            _tsundereQuotes = cfgTask.Result.TsundereQuotes;
            PopulateAdapters(adaptersTask.Result, cfgTask.Result);
            ApplyStatus(statusTask.Result);
        }
        catch (OperationCanceledException)
        {
        }
        catch (BackendNotRunningException)
        {
        }
        catch (ApiException ex)
        {
            ShowError(ex.Message);
        }
    }

    private void PopulateAdapters(IReadOnlyList<AdapterInfo> adapters, AppConfig cfg)
    {
        // Preserve previous unchecked choices if the user already interacted.
        HashSet<string>? previouslyChecked = _adapterCheckBoxes.Count > 0
            ? _adapterCheckBoxes
                .Where(cb => cb.IsChecked == true && cb.Tag is string)
                .Select(cb => (string)cb.Tag)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;

        IReadOnlyList<AdapterInfo> connected = TracerouteAdapterSelector.SelectConnectedAdapters(
            adapters,
            cfg.PrimaryAdapter,
            cfg.SecondaryAdapter);

        _adapterCheckBoxes.Clear();
        AdaptersWrap.Children.Clear();

        if (connected.Count == 0)
        {
            NoAdaptersText.Visibility = Visibility.Visible;
            return;
        }

        NoAdaptersText.Visibility = Visibility.Collapsed;
        foreach (AdapterInfo adapter in connected)
        {
            string ip = adapter.Ipv4.FirstOrDefault() ?? string.Empty;
            string label = string.IsNullOrEmpty(ip) ? adapter.Name : $"{adapter.Name} ({ip})";
            bool isChecked = previouslyChecked is null || previouslyChecked.Contains(adapter.Name);

            CheckBox cb = new()
            {
                Content = label,
                Tag = adapter.Name,
                IsChecked = isChecked,
                MinWidth = 0
            };
            _adapterCheckBoxes.Add(cb);
            AdaptersWrap.Children.Add(cb);
        }
    }

    private void ApplyStatus(TraceStatus status)
    {
        _currentStatus = status;
        UpdateControlsState();
        RenderSessions();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        ApplyLocalizedText();
        UpdateControlsState();
        RenderSessions();
    }

    private void OnSummaryStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        if (e.PropertyName == nameof(SummaryStore.IsConnected))
        {
            UpdateControlsState();
            if (_services.SummaryStore.IsConnected)
            {
                _ = LoadInitialDataAsync();
            }
        }
    }

    private void ApplyLocalizedText()
    {
        if (_services is null)
        {
            return;
        }

        var loc = _services.Localizer;
        PageTitleText.Text = loc["Traceroute.Title"];
        CopyReportButtonText.Text = loc["Traceroute.Action.CopyReport"];
        CopyImageButtonText.Text = loc["Traceroute.Action.CopyImage"];
        TargetLabelText.Text = loc["Traceroute.TargetLabel"];
        TargetTextBox.PlaceholderText = loc["Traceroute.TargetPlaceholder"];
        RecentLabelText.Text = loc["Traceroute.RecentLabel"];
        AdaptersLabelText.Text = loc["Traceroute.AdaptersLabel"];
        NoAdaptersText.Text = loc["Traceroute.NoAdapters"];
        MaxHopsLabelText.Text = loc["Traceroute.MaxHopsLabel"];
        EmptyStateText.Text = loc["Traceroute.EmptyState"];
    }

    private void UpdateControlsState()
    {
        if (_services is null)
        {
            return;
        }

        var loc = _services.Localizer;
        bool connected = _services.SummaryStore.IsConnected;
        bool running = _currentStatus?.Running ?? false;
        bool hasSessions = (_currentStatus?.Sessions.Count ?? 0) > 0;

        StatusText.Text = running ? loc["Traceroute.Status.Running"] : loc["Traceroute.Status.Stopped"];
        StatusDot.Fill = StatusVisualHelper.GetStateBrush(running ? ProbeStateKind.Healthy : ProbeStateKind.Unknown);

        ToggleRunningButton.Content = running ? loc["Traceroute.Action.Stop"] : loc["Traceroute.Action.Start"];
        ToggleRunningButton.IsEnabled = connected && !_isBusy;
        TargetTextBox.IsEnabled = connected && !running;
        MaxHopsNumberBox.IsEnabled = connected && !running;
        foreach (CheckBox cb in _adapterCheckBoxes)
        {
            cb.IsEnabled = connected && !running;
        }

        CopyReportButton.IsEnabled = hasSessions && !_isBusy;
        CopyImageButton.IsEnabled = hasSessions && !_isBusy;
    }

    private void RenderSessions()
    {
        if (_services is null)
        {
            return;
        }

        var loc = _services.Localizer;
        CultureInfo culture = CultureInfo.CurrentCulture;
        IReadOnlyList<TraceSessionStatus> sessions = _currentStatus?.Sessions ?? [];

        EmptyStateCard.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionsGrid.Visibility = sessions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionsGrid.Children.Clear();
        SessionsGrid.ColumnDefinitions.Clear();
        SessionsGrid.RowDefinitions.Clear();

        if (sessions.Count == 0)
        {
            return;
        }

        int columns = _isWideSessionsLayout && sessions.Count > 1 ? Math.Min(sessions.Count, 2) : 1;
        int rows = (sessions.Count + columns - 1) / columns;
        for (int c = 0; c < columns; c++)
        {
            SessionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (int r = 0; r < rows; r++)
        {
            SessionsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (int i = 0; i < sessions.Count; i++)
        {
            Border card = BuildSessionCard(sessions[i], loc, culture);
            Grid.SetRow(card, i / columns);
            Grid.SetColumn(card, i % columns);
            SessionsGrid.Children.Add(card);
        }
    }

    private Border BuildSessionCard(TraceSessionStatus session, Core.Localization.ILocalizer loc, CultureInfo culture)
    {
        StackPanel root = new() { Spacing = 12 };

        // Adapter Header
        Grid header = new() { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        StackPanel titleStack = new() { Spacing = 2 };
        titleStack.Children.Add(new TextBlock
        {
            Text = session.Adapter,
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrWhiteSpace(session.SourceIp))
        {
            titleStack.Children.Add(new TextBlock
            {
                Text = session.SourceIp,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });
        }
        Grid.SetColumn(titleStack, 0);
        header.Children.Add(titleStack);

        StackPanel badges = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        string roundText = string.Format(culture, loc["Traceroute.Session.Rounds"], session.Rounds);
        if (session.Reached)
        {
            roundText += $" · {loc["Traceroute.Session.Reached"]}";
        }
        badges.Children.Add(new Border
        {
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3, 8, 3),
            Child = new TextBlock
            {
                Text = roundText,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"]
            }
        });
        Grid.SetColumn(badges, 1);
        header.Children.Add(badges);
        root.Children.Add(header);

        // Verdict Banner
        TracerouteVerdictBanner verdict = TracerouteVerdictFormatter.Format(
            session.Verdict,
            session.Rounds,
            _tsundereQuotes,
            loc);
        root.Children.Add(new InfoBar
        {
            IsOpen = true,
            IsClosable = false,
            Severity = verdict.Severity switch
            {
                TracerouteVerdictSeverity.Success => InfoBarSeverity.Success,
                TracerouteVerdictSeverity.Error => InfoBarSeverity.Error,
                TracerouteVerdictSeverity.Warning => InfoBarSeverity.Warning,
                _ => InfoBarSeverity.Informational
            },
            Message = verdict.Text
        });

        if (session.Blocked)
        {
            root.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Message = loc["Traceroute.Session.Blocked"]
            });
        }

        // Hop Table
        StackPanel table = new() { Spacing = 4 };
        table.Children.Add(BuildHopTableRow(
            loc["Traceroute.Table.Hop"],
            loc["Traceroute.Table.Host"],
            loc["Traceroute.Table.Loss"],
            loc["Traceroute.Table.Last"],
            loc["Traceroute.Table.Avg"],
            loc["Traceroute.Table.Best"],
            loc["Traceroute.Table.Worst"],
            loc["Traceroute.Table.Jitter"],
            (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            background: null,
            isHeader: true));

        table.Children.Add(new Border
        {
            Height = 1,
            Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"]
        });

        bool isDark = ActualTheme == ElementTheme.Dark;
        Brush primaryFg = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        Brush mutedFg = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"];
        Brush lossFg = StatusVisualHelper.GetStateBrush(ProbeStateKind.Down);
        Brush warnFg = StatusVisualHelper.GetStateBrush(ProbeStateKind.Degraded);
        Brush lossTint = new SolidColorBrush(isDark
            ? Color.FromArgb(28, 255, 153, 164)
            : Color.FromArgb(20, 196, 43, 28));

        foreach (TraceHopStats hop in session.Hops)
        {
            bool lossy = TracerouteReportFormatter.IsLossyHop(hop);
            bool unanswered = hop.Received == 0;
            Brush rowFg = unanswered ? mutedFg : primaryFg;
            Brush cellLossFg = !lossy
                ? primaryFg
                : (unanswered ? mutedFg : (hop.LossPct >= 5.0 ? lossFg : warnFg));
            Brush? rowBg = lossy && !unanswered ? lossTint : null;

            table.Children.Add(BuildHopTableRow(
                hop.Hop.ToString(CultureInfo.InvariantCulture),
                TracerouteReportFormatter.FormatHopHost(hop),
                TracerouteReportFormatter.FormatLoss(hop.LossPct, culture),
                TracerouteReportFormatter.FormatMs(hop.LastMs, culture),
                TracerouteReportFormatter.FormatMs(hop.AvgMs, culture),
                TracerouteReportFormatter.FormatMs(hop.BestMs, culture),
                TracerouteReportFormatter.FormatMs(hop.WorstMs, culture),
                TracerouteReportFormatter.FormatMs(hop.JitterMs, culture),
                rowFg,
                cellLossFg,
                rowBg,
                isHeader: false));
        }

        root.Children.Add(table);

        return new Border
        {
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16),
            Child = root
        };
    }

    private static Border BuildHopTableRow(
        string hop,
        string host,
        string loss,
        string last,
        string avg,
        string best,
        string worst,
        string jitter,
        Brush foreground,
        Brush lossForeground,
        Brush? background,
        bool isHeader)
    {
        Grid grid = new() { ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Style textStyle = (Style)Application.Current.Resources[isHeader ? "CaptionTextBlockStyle" : "BodyTextBlockStyle"];

        TextBlock MakeCell(string text, int col, Brush fg, HorizontalAlignment align, bool bold = false)
        {
            TextBlock tb = new()
            {
                Text = text,
                Style = textStyle,
                Foreground = fg,
                HorizontalAlignment = align,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            if (bold)
            {
                tb.FontWeight = FontWeights.SemiBold;
            }
            Grid.SetColumn(tb, col);
            return tb;
        }

        grid.Children.Add(MakeCell(hop, 0, foreground, HorizontalAlignment.Left));
        grid.Children.Add(MakeCell(host, 1, foreground, HorizontalAlignment.Left));
        grid.Children.Add(MakeCell(loss, 2, lossForeground, HorizontalAlignment.Right, bold: !isHeader && !ReferenceEquals(lossForeground, foreground)));
        grid.Children.Add(MakeCell(last, 3, foreground, HorizontalAlignment.Right));
        grid.Children.Add(MakeCell(avg, 4, foreground, HorizontalAlignment.Right));
        grid.Children.Add(MakeCell(best, 5, foreground, HorizontalAlignment.Right));
        grid.Children.Add(MakeCell(worst, 6, foreground, HorizontalAlignment.Right));
        grid.Children.Add(MakeCell(jitter, 7, foreground, HorizontalAlignment.Right));

        return new Border
        {
            Background = background,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 4, 6, 4),
            Child = grid
        };
    }

    private void TargetTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && (_currentStatus?.Running != true))
        {
            ToggleRunningButton_Click(sender, new RoutedEventArgs());
        }
    }

    private async void ToggleRunningButton_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null || _isBusy)
        {
            return;
        }

        FeedbackInfoBar.IsOpen = false;
        var loc = _services.Localizer;

        if (_currentStatus?.Running == true)
        {
            _isBusy = true;
            UpdateControlsState();
            try
            {
                TraceStatus stopped = await _services.ApiClient.StopTraceAsync(_pageCts?.Token ?? CancellationToken.None);
                ApplyStatus(stopped);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally
            {
                _isBusy = false;
                UpdateControlsState();
            }
            return;
        }

        string target = TargetTextBox.Text.Trim();
        if (string.IsNullOrEmpty(target))
        {
            ShowError(loc["Traceroute.Error.EmptyTarget"]);
            return;
        }

        List<string> selectedAdapters = _adapterCheckBoxes
            .Where(cb => cb.IsChecked == true && cb.Tag is string)
            .Select(cb => (string)cb.Tag)
            .ToList();
        if (_adapterCheckBoxes.Count > 0 && selectedAdapters.Count == 0)
        {
            ShowError(loc["Traceroute.Error.NoAdapters"]);
            return;
        }

        double rawHops = MaxHopsNumberBox.Value;
        int maxHops = double.IsNaN(rawHops) ? TracerouteState.DefaultMaxHops : Math.Clamp((int)Math.Round(rawHops), 1, 64);
        MaxHopsNumberBox.Value = maxHops;

        _isBusy = true;
        UpdateControlsState();
        try
        {
            TraceStatus started = await _services.ApiClient.StartTraceAsync(
                new TraceStartRequest
                {
                    Target = target,
                    Adapters = selectedAdapters.Count > 0 ? selectedAdapters : null,
                    MaxHops = maxHops
                },
                _pageCts?.Token ?? CancellationToken.None);

            TracerouteState saved = _services.WindowStateStore.RecordTracerouteTarget(target, maxHops);
            RenderRecentTargets(saved.RecentTargets);
            ApplyStatus(started);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            _isBusy = false;
            UpdateControlsState();
        }
    }

    private void CopyReportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null || _currentStatus is null || _currentStatus.Sessions.Count == 0)
        {
            return;
        }

        FeedbackInfoBar.IsOpen = false;
        var loc = _services.Localizer;
        CultureInfo culture = PingTimeAxis.CultureFor(loc.CurrentLanguage, CultureInfo.CurrentCulture);
        string text = TracerouteReportFormatter.BuildTextReport(
            _currentStatus,
            DateTimeOffset.Now,
            _tsundereQuotes,
            loc,
            culture);

        DataPackage package = new();
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
        ShowSuccess(loc["Traceroute.Copy.Success"]);
    }

    private async void CopyImageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_services is null || _currentStatus is null || _currentStatus.Sessions.Count == 0)
        {
            return;
        }

        FeedbackInfoBar.IsOpen = false;
        var loc = _services.Localizer;
        _isBusy = true;
        UpdateControlsState();
        try
        {
            CultureInfo culture = PingTimeAxis.CultureFor(loc.CurrentLanguage, CultureInfo.CurrentCulture);
            bool isDark = ActualTheme == ElementTheme.Dark;
            using InMemoryRandomAccessStream png = await TracerouteReportImage.RenderPngAsync(
                ReportHost,
                _currentStatus,
                _tsundereQuotes,
                loc,
                AppVersion.Of(typeof(TraceroutePage).Assembly),
                DateTimeOffset.Now,
                culture,
                isDark);

            DataPackage package = new();
            package.SetBitmap(RandomAccessStreamReference.CreateFromStream(png));
            Clipboard.SetContent(package);
            Clipboard.Flush();
            ShowSuccess(loc["Traceroute.CopyImage.Success"]);
        }
        catch (Exception ex)
        {
            ShowError(string.Format(CultureInfo.CurrentCulture, loc["Traceroute.CopyImage.Failed"], ex.Message));
        }
        finally
        {
            _isBusy = false;
            UpdateControlsState();
        }
    }

    private void ShowError(string message)
    {
        if (_services is null)
        {
            return;
        }

        FeedbackInfoBar.Severity = InfoBarSeverity.Error;
        FeedbackInfoBar.Title = _services.Localizer["Traceroute.Error.Title"];
        FeedbackInfoBar.Message = message;
        FeedbackInfoBar.IsOpen = true;
    }

    private void ShowSuccess(string message)
    {
        if (_services is null)
        {
            return;
        }

        FeedbackInfoBar.Severity = InfoBarSeverity.Success;
        FeedbackInfoBar.Title = _services.Localizer["Traceroute.Title"];
        FeedbackInfoBar.Message = message;
        FeedbackInfoBar.IsOpen = true;
    }
}
