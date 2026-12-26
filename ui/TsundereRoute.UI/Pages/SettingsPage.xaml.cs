using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Settings;
using TsundereRoute.UI.Core.Tray;
using TsundereRoute.UI.Services;
using Windows.System;

namespace TsundereRoute.UI.Pages;

public sealed partial class SettingsPage : Page
{
    private const double UnsavedBarStackThreshold = 520.0;

    private AppServices? _services;
    private SettingsViewModel? _viewModel;
    private bool _isSyncingUi;
    private bool _isUnsavedBarStacked;
    private string _activeUser = string.Empty;
    private bool _isSyncingAutostart;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _wifiRefreshTimer;
    private CancellationTokenSource? _pageCts;
    private readonly StartupRegistration _startup = StartupRegistration.ForTray(
        TrayProcessInfo.TrayExeFromUiDirectory(AppContext.BaseDirectory));

    public SettingsPage()
    {
        InitializeComponent();
    }

    public bool HasUnsavedChanges => _viewModel?.IsDirty == true;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _services = e.Parameter as AppServices ?? App.CurrentApp?.Services;
        if (_services is null)
        {
            return;
        }

        _viewModel = new SettingsViewModel(_services.ApiClient, _services.Localizer);
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        WifiPriorityListView.ItemsSource = _viewModel.WifiPrioritySsids;
        ProbeTargetsListView.ItemsSource = _viewModel.ProbeTargets;

        _services.Localizer.LanguageChanged += OnLanguageChanged;
        _services.SummaryStore.PropertyChanged += OnSummaryStorePropertyChanged;

        _pageCts = new CancellationTokenSource();
        _services.Activity.Changed += OnActivityChanged;

        ApplyLocalizedText();
        SyncAllControlsFromViewModel();
        UpdateResponsiveLayout(ActualWidth);

        SyncAutostartToggle();
        HoldFullscreenToggleSwitch.IsOn = _services.WindowStateStore.LoadNotificationPreferences().HoldDuringFullscreen;
        AutoUpdateToggleSwitch.IsOn = _services.Updates.AutoCheck;

        if (_services.Activity.IsActive)
        {
            StartWifiRefreshTimer();
        }

        await _viewModel.LoadAsync(_pageCts.Token);
        SyncAllControlsFromViewModel();
        await LoadActiveUserAsync(_services);
    }

    // Autostart is a per-user registry entry, so it applies at once instead of
    // waiting for Save. Task Manager can change it too, hence the re-read.
    private void SyncAutostartToggle()
    {
        _isSyncingAutostart = true;
        try
        {
            AutostartToggleSwitch.IsOn = _startup.IsEnabled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AutostartToggleSwitch.IsEnabled = false;
        }
        finally
        {
            _isSyncingAutostart = false;
        }
    }

    private void AutostartToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingAutostart || _services is null || AutostartToggleSwitch.IsOn == _startup.IsEnabled)
        {
            return;
        }

        try
        {
            if (AutostartToggleSwitch.IsOn)
            {
                _startup.Enable();
            }
            else
            {
                _startup.Disable();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            FeedbackInfoBar.Severity = InfoBarSeverity.Error;
            FeedbackInfoBar.Message = _services.Localizer.Format("Settings.AutostartError", ex.Message);
            FeedbackInfoBar.IsOpen = true;
            SyncAutostartToggle();
        }
    }

    private void HoldFullscreenToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_services is null)
        {
            return;
        }

        bool wanted = HoldFullscreenToggleSwitch.IsOn;
        if (wanted != _services.WindowStateStore.LoadNotificationPreferences().HoldDuringFullscreen)
        {
            _services.WindowStateStore.UpdateNotificationPreferences(prefs => prefs with { HoldDuringFullscreen = wanted });
            // The tray shows the toasts, so it must re-read the preference.
            TrayLink.NotifySettingsChanged();
        }
    }

    private void AutoUpdateToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_services is not null && AutoUpdateToggleSwitch.IsOn != _services.Updates.AutoCheck)
        {
            _services.Updates.AutoCheck = AutoUpdateToggleSwitch.IsOn;
        }
    }

    private async Task LoadActiveUserAsync(AppServices services)
    {
        try
        {
            HealthResponse health = await services.ApiClient.GetHealthAsync();
            _activeUser = health.ActiveUser;
            UpdateConfigPathDescription();
        }
        catch (Exception)
        {
            // The connection banner already reports an unreachable backend.
        }
    }

    private void UpdateConfigPathDescription()
    {
        if (_services is null)
        {
            return;
        }

        ILocalizer loc = _services.Localizer;
        string location = loc["Settings.ConfigPathUnavailable"];
        ConfigPathCard.Description = _activeUser.Length == 0
            ? location
            : $"{loc.Format("Settings.ConfigPathActiveUser", _activeUser)} {location}";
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

        bool stackUnsavedBar = width < UnsavedBarStackThreshold;
        if (_isUnsavedBarStacked != stackUnsavedBar)
        {
            _isUnsavedBarStacked = stackUnsavedBar;
            if (stackUnsavedBar)
            {
                UnsavedActionsColumn.Width = new GridLength(0);
                Grid.SetRow(UnsavedActionsPanel, 1);
                Grid.SetColumn(UnsavedActionsPanel, 0);
                UnsavedActionsPanel.HorizontalAlignment = HorizontalAlignment.Left;
            }
            else
            {
                UnsavedActionsColumn.Width = GridLength.Auto;
                Grid.SetRow(UnsavedActionsPanel, 0);
                Grid.SetColumn(UnsavedActionsPanel, 1);
                UnsavedActionsPanel.HorizontalAlignment = HorizontalAlignment.Right;
            }
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        StopWifiRefreshTimer();
        if (_services is not null)
        {
            _services.Activity.Changed -= OnActivityChanged;
        }

        _pageCts?.Cancel();
        _pageCts?.Dispose();
        _pageCts = null;

        if (_services is not null)
        {
            _services.Localizer.LanguageChanged -= OnLanguageChanged;
            _services.SummaryStore.PropertyChanged -= OnSummaryStorePropertyChanged;
        }

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }
    }

    private void OnActivityChanged(object? sender, bool active)
    {
        if (active)
        {
            StartWifiRefreshTimer();
            _ = RefreshWifiNetworksAsync();
        }
        else
        {
            StopWifiRefreshTimer();
        }
    }

    private void StartWifiRefreshTimer()
    {
        StopWifiRefreshTimer();
        _wifiRefreshTimer = DispatcherQueue.CreateTimer();
        _wifiRefreshTimer.Interval = TimeSpan.FromSeconds(10);
        _wifiRefreshTimer.Tick += async (_, _) => await RefreshWifiNetworksAsync();
        _wifiRefreshTimer.Start();
    }

    private void StopWifiRefreshTimer()
    {
        if (_wifiRefreshTimer is null)
        {
            return;
        }

        _wifiRefreshTimer.Stop();
        _wifiRefreshTimer = null;
    }

    private async Task RefreshWifiNetworksAsync()
    {
        if (_viewModel is null || _pageCts is null || _pageCts.IsCancellationRequested)
        {
            return;
        }

        await _viewModel.RefreshWifiNetworksAsync(_pageCts.Token);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        ApplyLocalizedText();
        SyncValidationAndStatusUi();
    }

    private async void OnSummaryStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_services is null || _viewModel is null)
        {
            return;
        }

        if ((string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(SummaryStore.ConnectionState)) &&
            _services.SummaryStore.ConnectionState == ConnectionState.Connected &&
            !_viewModel.IsLoaded &&
            !_viewModel.IsLoading)
        {
            await _viewModel.LoadAsync();
            SyncAllControlsFromViewModel();
        }
        else if ((string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(SummaryStore.Summary)) &&
                 _services.SummaryStore.Summary is { } summary &&
                 !_viewModel.IsUpdatingMode)
        {
            _viewModel.Mode = summary.Mode;
            SyncModeSelection();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isSyncingUi || _viewModel is null)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(SettingsViewModel.PrimaryAdapterOptions):
            case nameof(SettingsViewModel.SecondaryAdapterOptions):
            case nameof(SettingsViewModel.PrimaryAdapterMissing):
            case nameof(SettingsViewModel.SecondaryAdapterMissing):
                RebuildAdapterComboBoxes();
                break;

            case nameof(SettingsViewModel.SensitivityPreset):
                SyncSensitivitySelection();
                break;

            case nameof(SettingsViewModel.Mode):
                SyncModeSelection();
                break;

            case nameof(SettingsViewModel.WifiNetworks):
            case nameof(SettingsViewModel.WifiVisibilityHintKey):
                RefreshWifiRowVisuals();
                UpdateWifiVisibilityHint();
                if (WifiSsidInput.IsSuggestionListOpen)
                {
                    UpdateWifiSuggestions(WifiSsidInput.Text);
                }
                break;
        }

        SyncValidationAndStatusUi();
    }

    private void ApplyLocalizedText()
    {
        if (_services is null)
        {
            return;
        }

        var loc = _services.Localizer;
        PageTitleText.Text = loc["Settings.Title"];

        // General
        GeneralSectionHeader.Text = loc["Settings.Section.General"];
        LanguageCard.Header = loc["Settings.LanguageLabel"];
        LanguageCard.Description = loc["Settings.LanguageDescription"];
        LangAutoItem.Content = loc["Settings.LanguageAuto"];
        LangEnItem.Content = loc["Settings.LanguageEnglish"];
        LangIdItem.Content = loc["Settings.LanguageIndonesian"];

        ToastCard.Header = loc["Settings.ToastLabel"];
        ToastCard.Description = loc["Settings.ToastDescription"];
        RecoveryNotifyCard.Header = loc["Settings.RecoveryNotifyLabel"];
        RecoveryNotifyCard.Description = loc["Settings.RecoveryNotifyDescription"];
        HoldFullscreenCard.Header = loc["Settings.HoldFullscreenLabel"];
        HoldFullscreenCard.Description = loc["Settings.HoldFullscreenDescription"];
        TsundereQuotesCard.Header = loc["Settings.TsundereQuotesLabel"];
        TsundereQuotesCard.Description = loc["Settings.TsundereQuotesDescription"];
        AutostartCard.Header = loc["Settings.AutostartLabel"];
        AutostartCard.Description = loc["Settings.AutostartDescription"];

        UpdatesSectionHeader.Text = loc["Settings.UpdatesSection"];
        AutoUpdateCard.Header = loc["Settings.AutoUpdateLabel"];
        AutoUpdateCard.Description = loc["Settings.AutoUpdateDescription"];

        // Connections
        ConnectionsSectionHeader.Text = loc["Settings.Section.Connections"];
        PrimaryAdapterCard.Header = loc["Settings.PrimaryAdapterLabel"];
        PrimaryAdapterCard.Description = loc["Settings.PrimaryAdapterDescription"];
        SecondaryAdapterCard.Header = loc["Settings.SecondaryAdapterLabel"];
        SecondaryAdapterCard.Description = loc["Settings.SecondaryAdapterDescription"];
        ShowAllAdaptersCheckBox.Content = loc["Settings.ShowAllAdapters"];

        WifiPriorityTitleText.Text = loc["Settings.WifiPriorityLabel"];
        WifiPriorityDescriptionText.Text = loc["Settings.WifiPriorityDescription"];
        WifiSsidInput.PlaceholderText = loc["Settings.WifiInputPlaceholder"];
        AddWifiButton.Content = loc["Settings.WifiAddButton"];
        WifiEmptyText.Text = loc["Settings.WifiEmpty"];

        AutoConnectWifiCard.Header = loc["Settings.AutoConnectWifiLabel"];
        AutoConnectWifiCard.Description = loc["Settings.AutoConnectWifiDescription"];
        AutoRoamingCard.Header = loc["Settings.AutoRoamingLabel"];
        AutoRoamingCard.Description = loc["Settings.AutoRoamingDescription"];

        // Failover behaviour
        FailoverSectionHeader.Text = loc["Settings.Section.Failover"];
        PingTracerSectionHeader.Text = loc["Settings.Section.PingTracer"];
        HighPingCard.Header = loc["Settings.HighPingLabel"];
        HighPingCard.Description = loc["Settings.HighPingDescription"];
        ModeCard.Header = loc["Settings.ModeLabel"];
        ModeCard.Description = loc["Settings.ModeDescription"];
        ModeAutoItem.Content = loc["Mode.Auto"];
        ModeForcePrimaryItem.Content = loc["Mode.ForcePrimary"];
        ModeForceSecondaryItem.Content = loc["Mode.ForceSecondary"];

        FailoverPolicyCard.Header = loc["Settings.FailoverPolicyLabel"];
        FailoverPolicyCard.Description = loc["Settings.FailoverPolicyDescription"];
        PolicyAutoItem.Content = loc["Settings.FailoverPolicyAuto"];
        PolicyAskFirstItem.Content = loc["Settings.FailoverPolicyAskFirst"];

        SensitivityCard.Header = loc["Settings.SensitivityLabel"];
        SensitivityCard.Description = loc["Settings.SensitivityDescription"];
        SensitivityRelaxedItem.Content = loc["Settings.Sensitivity.Relaxed"];
        SensitivityBalancedItem.Content = loc["Settings.Sensitivity.Balanced"];
        SensitivitySensitiveItem.Content = loc["Settings.Sensitivity.Sensitive"];
        SensitivityCustomItem.Content = loc["Settings.Sensitivity.Custom"];

        AdvancedHeaderText.Text = loc["Settings.AdvancedLabel"];
        AdvancedDescriptionText.Text = loc["Settings.AdvancedDescription"];

        ProbeIntervalCard.Header = loc["Settings.ProbeIntervalLabel"];
        ProbeIntervalCard.Description = loc["Settings.ProbeIntervalDescription"];
        ProbeTimeoutCard.Header = loc["Settings.ProbeTimeoutLabel"];
        ProbeTimeoutCard.Description = loc["Settings.ProbeTimeoutDescription"];
        FailoverThresholdCard.Header = loc["Settings.FailoverThresholdLabel"];
        FailoverThresholdCard.Description = loc["Settings.FailoverThresholdDescription"];
        RecoveryThresholdCard.Header = loc["Settings.RecoveryThresholdLabel"];
        RecoveryThresholdCard.Description = loc["Settings.RecoveryThresholdDescription"];
        WifiFailoverThresholdCard.Header = loc["Settings.WifiFailoverThresholdLabel"];
        WifiFailoverThresholdCard.Description = loc["Settings.WifiFailoverThresholdDescription"];
        WifiRoamCooldownCard.Header = loc["Settings.WifiRoamCooldownLabel"];
        WifiRoamCooldownCard.Description = loc["Settings.WifiRoamCooldownDescription"];
        ToastCooldownCard.Header = loc["Settings.ToastCooldownLabel"];
        ToastCooldownCard.Description = loc["Settings.ToastCooldownDescription"];

        ProbeTargetsCard.Header = loc["Settings.ProbeTargetsLabel"];
        ProbeTargetsCard.Description = loc["Settings.ProbeTargetsDescription"];
        ProbeTargetInput.PlaceholderText = loc["Settings.ProbeTargetPlaceholder"];
        AddProbeTargetButton.Content = loc["Settings.ProbeTargetAdd"];

        MetricsWarningText.Text = loc["Settings.MetricsWarning"];
        PrimaryActiveMetricLabelText.Text = loc["Settings.PrimaryActiveMetricLabel"];
        PrimaryInactiveMetricLabelText.Text = loc["Settings.PrimaryInactiveMetricLabel"];
        SecondaryActiveMetricLabelText.Text = loc["Settings.SecondaryActiveMetricLabel"];
        SecondaryInactiveMetricLabelText.Text = loc["Settings.SecondaryInactiveMetricLabel"];

        // About this config
        AboutConfigSectionHeader.Text = loc["Settings.Section.AboutConfig"];
        ConfigPathCard.Header = loc["Settings.ConfigPathLabel"];
        UpdateConfigPathDescription();
        RestoreDefaultsCard.Header = loc["Settings.RestoreDefaultsLabel"];
        RestoreDefaultsCard.Description = loc["Settings.RestoreDefaultsDescription"];
        RestoreDefaultsButton.Content = loc["Settings.RestoreDefaultsButton"];
        RestoreConfirmText.Text = loc["Settings.RestoreConfirmPrompt"];
        ConfirmRestoreButton.Content = loc["Settings.RestoreConfirmYes"];
        CancelRestoreButton.Content = loc["Settings.RestoreConfirmCancel"];

        // Bottom bar
        UnsavedChangesText.Text = loc["Settings.UnsavedChanges"];
        DiscardButton.Content = loc["Settings.Discard"];
        SaveButton.Content = loc["Settings.Save"];

        bool prevSync = _isSyncingUi;
        _isSyncingUi = true;
        try
        {
            RefreshComboBoxSelectionText(LanguageComboBox);
            RefreshComboBoxSelectionText(ModeComboBox);
            RefreshComboBoxSelectionText(FailoverPolicyComboBox);
            RefreshComboBoxSelectionText(SensitivityComboBox);
        }
        finally
        {
            _isSyncingUi = prevSync;
        }

        RebuildAdapterComboBoxes();
    }

    private static void RefreshComboBoxSelectionText(ComboBox comboBox)
    {
        object? selected = comboBox.SelectedItem;
        if (selected is not null)
        {
            comboBox.SelectedItem = null;
            comboBox.SelectedItem = selected;
        }
    }

    private void SyncAllControlsFromViewModel()
    {
        if (_viewModel is null || _services is null)
        {
            return;
        }

        _isSyncingUi = true;
        try
        {
            LanguageComboBox.SelectedItem = _viewModel.Language switch
            {
                "en" => LangEnItem,
                "id" => LangIdItem,
                _ => LangAutoItem
            };

            ToastToggleSwitch.IsOn = _viewModel.EnableWindowsToast;
            RecoveryNotifyToggleSwitch.IsOn = _viewModel.NotifyOnRecovery;
            TsundereQuotesToggleSwitch.IsOn = _viewModel.TsundereQuotes;
            AutoConnectWifiToggleSwitch.IsOn = _viewModel.AutoConnectFallbackWifi;
            AutoRoamingToggleSwitch.IsOn = _viewModel.AutoWifiRoaming;

            RebuildAdapterComboBoxes();

            ModeComboBox.SelectedItem = _viewModel.Mode switch
            {
                LinkMode.ForcePrimary => ModeForcePrimaryItem,
                LinkMode.ForceSecondary => ModeForceSecondaryItem,
                _ => ModeAutoItem
            };

            FailoverPolicyComboBox.SelectedItem = _viewModel.FailoverPolicy == FailoverPolicyKind.AskFirst
                ? PolicyAskFirstItem
                : PolicyAutoItem;

            SyncSensitivitySelection();

            ProbeIntervalBox.Value = _viewModel.ProbeIntervalMs;
            ProbeTimeoutBox.Value = _viewModel.ProbeTimeoutMs;
            FailoverThresholdBox.Value = _viewModel.FailoverThreshold;
            RecoveryThresholdBox.Value = _viewModel.RecoveryThreshold;
            WifiFailoverThresholdBox.Value = _viewModel.WifiFailoverThreshold;
            WifiRoamCooldownBox.Value = _viewModel.WifiRoamCooldownSec;
            ToastCooldownBox.Value = _viewModel.ToastCooldownSec;
            HighPingBox.Value = _viewModel.HighPingMs;
            PrimaryActiveMetricBox.Value = _viewModel.PrimaryActiveMetric;
            PrimaryInactiveMetricBox.Value = _viewModel.PrimaryInactiveMetric;
            SecondaryActiveMetricBox.Value = _viewModel.SecondaryActiveMetric;
            SecondaryInactiveMetricBox.Value = _viewModel.SecondaryInactiveMetric;
        }
        finally
        {
            _isSyncingUi = false;
        }

        SyncValidationAndStatusUi();
    }

    private void SyncSensitivitySelection()
    {
        if (_viewModel is null)
        {
            return;
        }

        bool prev = _isSyncingUi;
        _isSyncingUi = true;
        try
        {
            SensitivityComboBox.SelectedItem = _viewModel.SensitivityPreset switch
            {
                SensitivityPresetKind.Relaxed => SensitivityRelaxedItem,
                SensitivityPresetKind.Balanced => SensitivityBalancedItem,
                SensitivityPresetKind.Sensitive => SensitivitySensitiveItem,
                _ => SensitivityCustomItem
            };
        }
        finally
        {
            _isSyncingUi = prev;
        }
    }

    private void SyncModeSelection()
    {
        if (_viewModel is null)
        {
            return;
        }

        bool prev = _isSyncingUi;
        _isSyncingUi = true;
        try
        {
            ModeComboBox.SelectedItem = _viewModel.Mode switch
            {
                LinkMode.ForcePrimary => ModeForcePrimaryItem,
                LinkMode.ForceSecondary => ModeForceSecondaryItem,
                _ => ModeAutoItem
            };
        }
        finally
        {
            _isSyncingUi = prev;
        }
    }

    private void RebuildAdapterComboBoxes()
    {
        if (_viewModel is null || _services is null)
        {
            return;
        }

        bool prev = _isSyncingUi;
        _isSyncingUi = true;
        try
        {
            PopulateAdapterComboBox(PrimaryAdapterComboBox, _viewModel.PrimaryAdapterOptions, _viewModel.PrimaryAdapter);
            var noPrimary = new ComboBoxItem { Tag = string.Empty, Content = _services.Localizer["Settings.PrimaryAdapterNone"] };
            PrimaryAdapterComboBox.Items.Insert(0, noPrimary);
            if (_viewModel.IsLoaded && string.IsNullOrEmpty(_viewModel.PrimaryAdapter))
            {
                PrimaryAdapterComboBox.SelectedItem = noPrimary;
            }
            PopulateAdapterComboBox(SecondaryAdapterComboBox, _viewModel.SecondaryAdapterOptions, _viewModel.SecondaryAdapter);
            ShowAllAdaptersCheckBox.IsChecked = _viewModel.ShowAllAdapters;
        }
        finally
        {
            _isSyncingUi = prev;
        }
    }

    private void ShowAllAdaptersCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi || _viewModel is null)
        {
            return;
        }

        _viewModel.ShowAllAdapters = ShowAllAdaptersCheckBox.IsChecked == true;
        RebuildAdapterComboBoxes();
    }

    private void PopulateAdapterComboBox(
        ComboBox comboBox,
        IReadOnlyList<AdapterOption> options,
        string selectedName)
    {
        comboBox.Items.Clear();
        ComboBoxItem? selectedItem = null;

        foreach (AdapterOption opt in options)
        {
            var item = new ComboBoxItem
            {
                Tag = opt.Name,
                IsEnabled = opt.IsEnabled,
                Content = BuildAdapterItemContent(opt)
            };

            comboBox.Items.Add(item);
            if (string.Equals(opt.Name, selectedName, StringComparison.OrdinalIgnoreCase))
            {
                selectedItem = item;
            }
        }

        comboBox.SelectedItem = selectedItem;
    }

    private StackPanel BuildAdapterItemContent(AdapterOption opt)
    {
        string notFoundSuffix = _services?.Localizer["Settings.AdapterNotFoundSuffix"] ?? " (not found)";
        string titleText = opt.IsMissing ? $"{opt.Name}{notFoundSuffix}" : opt.Name;

        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10
        };

        var icon = new FontIcon
        {
            Glyph = opt.TypeGlyph,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        };
        row.Children.Add(icon);

        var textStack = new StackPanel { Spacing = 1 };
        var nameBlock = new TextBlock
        {
            Text = titleText,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        if (opt.IsMissing && Application.Current.Resources.TryGetValue("StatusDegradedBrush", out object? warnBrush) && warnBrush is Brush brush)
        {
            nameBlock.Foreground = brush;
        }

        textStack.Children.Add(nameBlock);

        if (!string.IsNullOrEmpty(opt.SecondaryText))
        {
            textStack.Children.Add(new TextBlock
            {
                Text = opt.SecondaryText,
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        row.Children.Add(textStack);
        return row;
    }

    private void SyncValidationAndStatusUi()
    {
        if (_viewModel is null || _services is null)
        {
            return;
        }

        var loc = _services.Localizer;

        // Routing mode only means something with two adapters.
        ModeCard.Visibility = string.IsNullOrEmpty(_viewModel.PrimaryAdapter) ? Visibility.Collapsed : Visibility.Visible;

        // Adapter missing warnings
        if (_viewModel.PrimaryAdapterMissing)
        {
            PrimaryAdapterWarningText.Text = loc.Format("Settings.AdapterMissingWarning", _viewModel.PrimaryAdapter);
            PrimaryAdapterWarningText.Visibility = Visibility.Visible;
        }
        else
        {
            PrimaryAdapterWarningText.Visibility = Visibility.Collapsed;
        }

        if (_viewModel.SecondaryAdapterMissing)
        {
            SecondaryAdapterWarningText.Text = loc.Format("Settings.AdapterMissingWarning", _viewModel.SecondaryAdapter);
            SecondaryAdapterWarningText.Visibility = Visibility.Visible;
        }
        else
        {
            SecondaryAdapterWarningText.Visibility = Visibility.Collapsed;
        }

        SetInlineError(AdaptersErrorText, _viewModel.AdaptersErrorKey);
        SetRawInlineError(AdaptersLoadErrorText, _viewModel.AdaptersLoadError);
        SetRawInlineError(WifiProfilesLoadErrorText, _viewModel.WifiProfilesLoadError);
        SetInlineError(ProbeIntervalErrorText, _viewModel.ProbeIntervalErrorKey);
        SetInlineError(ProbeTimeoutErrorText, _viewModel.ProbeTimeoutErrorKey);
        SetInlineError(FailoverThresholdErrorText, _viewModel.FailoverThresholdErrorKey);
        SetInlineError(RecoveryThresholdErrorText, _viewModel.RecoveryThresholdErrorKey);
        SetInlineError(WifiFailoverThresholdErrorText, _viewModel.WifiFailoverThresholdErrorKey);
        SetInlineError(WifiRoamCooldownErrorText, _viewModel.WifiRoamCooldownErrorKey);
        SetInlineError(ToastCooldownErrorText, _viewModel.ToastCooldownErrorKey);
        SetInlineError(HighPingErrorText, _viewModel.HighPingErrorKey);
        SetInlineError(PrimaryActiveMetricErrorText, _viewModel.PrimaryActiveMetricErrorKey);
        SetInlineError(PrimaryInactiveMetricErrorText, _viewModel.PrimaryInactiveMetricErrorKey);
        SetInlineError(SecondaryActiveMetricErrorText, _viewModel.SecondaryActiveMetricErrorKey);
        SetInlineError(SecondaryInactiveMetricErrorText, _viewModel.SecondaryInactiveMetricErrorKey);

        if (_viewModel.ProbeTargetsErrorKey is not null)
        {
            SetInlineError(ProbeTargetErrorText, _viewModel.ProbeTargetsErrorKey);
        }

        WifiEmptyText.Visibility = _viewModel.WifiPrioritySsids.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshWifiRowVisuals();
        UpdateWifiVisibilityHint();

        // Sticky bottom bar
        UnsavedBar.Visibility = _viewModel.IsDirty ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.IsEnabled = _viewModel.CanSave;
        DiscardButton.IsEnabled = !_viewModel.IsSaving;

        // Feedback InfoBar
        if (!string.IsNullOrEmpty(_viewModel.LoadError))
        {
            FeedbackInfoBar.Severity = InfoBarSeverity.Error;
            FeedbackInfoBar.Title = loc["Settings.LoadErrorTitle"];
            FeedbackInfoBar.Message = _viewModel.LoadError;
            FeedbackInfoBar.IsOpen = true;
        }
        else if (!string.IsNullOrEmpty(_viewModel.SaveError))
        {
            FeedbackInfoBar.Severity = InfoBarSeverity.Error;
            FeedbackInfoBar.Title = loc["Settings.SaveErrorTitle"];
            FeedbackInfoBar.Message = _viewModel.SaveError;
            FeedbackInfoBar.IsOpen = true;
        }
        else if (_viewModel.SaveSucceeded)
        {
            FeedbackInfoBar.Severity = InfoBarSeverity.Success;
            FeedbackInfoBar.Title = loc["Settings.SaveSuccessTitle"];
            FeedbackInfoBar.Message = loc["Settings.SaveSuccessMessage"];
            FeedbackInfoBar.IsOpen = true;
        }
        else
        {
            FeedbackInfoBar.IsOpen = false;
        }
    }

    private static void SetRawInlineError(TextBlock target, string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            target.Visibility = Visibility.Collapsed;
            target.Text = string.Empty;
        }
        else
        {
            target.Text = message;
            target.Visibility = Visibility.Visible;
        }
    }

    private void SetInlineError(TextBlock target, string? errorKey)
    {
        if (_services is null || string.IsNullOrEmpty(errorKey))
        {
            target.Visibility = Visibility.Collapsed;
            target.Text = string.Empty;
        }
        else
        {
            target.Text = _services.Localizer[errorKey];
            target.Visibility = Visibility.Visible;
        }
    }

    private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi || _viewModel is null)
        {
            return;
        }

        if (LanguageComboBox.SelectedItem is ComboBoxItem item)
        {
            string code = ReferenceEquals(item, LangAutoItem)
                ? string.Empty
                : (item.Tag as string ?? string.Empty);
            _viewModel.Language = code;
        }
    }

    private void ToastToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi || _viewModel is null)
        {
            return;
        }

        _viewModel.EnableWindowsToast = ToastToggleSwitch.IsOn;
    }

    private void RecoveryNotifyToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi || _viewModel is null)
        {
            return;
        }

        _viewModel.NotifyOnRecovery = RecoveryNotifyToggleSwitch.IsOn;
    }

    private void TsundereQuotesToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi || _viewModel is null)
        {
            return;
        }

        _viewModel.TsundereQuotes = TsundereQuotesToggleSwitch.IsOn;
    }

    private void PrimaryAdapterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi || _viewModel is null)
        {
            return;
        }

        if (PrimaryAdapterComboBox.SelectedItem is ComboBoxItem item && item.Tag is string name)
        {
            _viewModel.PrimaryAdapter = name;
        }
    }

    private void SecondaryAdapterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi || _viewModel is null)
        {
            return;
        }

        if (SecondaryAdapterComboBox.SelectedItem is ComboBoxItem item && item.Tag is string name)
        {
            _viewModel.SecondaryAdapter = name;
        }
    }

    private void AutoConnectWifiToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi || _viewModel is null)
        {
            return;
        }

        _viewModel.AutoConnectFallbackWifi = AutoConnectWifiToggleSwitch.IsOn;
    }

    private void AutoRoamingToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingUi || _viewModel is null)
        {
            return;
        }

        _viewModel.AutoWifiRoaming = AutoRoamingToggleSwitch.IsOn;
    }

    private async void ModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi || _viewModel is null || _services is null)
        {
            return;
        }

        if (ModeComboBox.SelectedItem is ComboBoxItem item && item.Tag is string mode)
        {
            (bool ok, string? error) = await _viewModel.SetModeImmediateAsync(mode);
            if (!ok && !string.IsNullOrEmpty(error))
            {
                FeedbackInfoBar.Severity = InfoBarSeverity.Error;
                FeedbackInfoBar.Title = _services.Localizer["Settings.ModeErrorTitle"];
                FeedbackInfoBar.Message = error;
                FeedbackInfoBar.IsOpen = true;
            }
        }
    }

    private void FailoverPolicyComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi || _viewModel is null)
        {
            return;
        }

        if (FailoverPolicyComboBox.SelectedItem is ComboBoxItem item && item.Tag is string policy)
        {
            _viewModel.FailoverPolicy = policy;
        }
    }

    private void SensitivityComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingUi || _viewModel is null)
        {
            return;
        }

        if (SensitivityComboBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            Enum.TryParse(tag, out SensitivityPresetKind preset) &&
            preset != SensitivityPresetKind.Custom)
        {
            _viewModel.SensitivityPreset = preset;
            _isSyncingUi = true;
            try
            {
                ProbeIntervalBox.Value = _viewModel.ProbeIntervalMs;
                ProbeTimeoutBox.Value = _viewModel.ProbeTimeoutMs;
                FailoverThresholdBox.Value = _viewModel.FailoverThreshold;
                RecoveryThresholdBox.Value = _viewModel.RecoveryThreshold;
                WifiFailoverThresholdBox.Value = _viewModel.WifiFailoverThreshold;
            }
            finally
            {
                _isSyncingUi = false;
            }

            SyncValidationAndStatusUi();
        }
    }

    private void NumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isSyncingUi || _viewModel is null)
        {
            return;
        }

        double val = args.NewValue;
        if (ReferenceEquals(sender, ProbeIntervalBox)) _viewModel.ProbeIntervalMs = val;
        else if (ReferenceEquals(sender, ProbeTimeoutBox)) _viewModel.ProbeTimeoutMs = val;
        else if (ReferenceEquals(sender, FailoverThresholdBox)) _viewModel.FailoverThreshold = val;
        else if (ReferenceEquals(sender, RecoveryThresholdBox)) _viewModel.RecoveryThreshold = val;
        else if (ReferenceEquals(sender, WifiFailoverThresholdBox)) _viewModel.WifiFailoverThreshold = val;
        else if (ReferenceEquals(sender, WifiRoamCooldownBox)) _viewModel.WifiRoamCooldownSec = val;
        else if (ReferenceEquals(sender, ToastCooldownBox)) _viewModel.ToastCooldownSec = val;
        else if (ReferenceEquals(sender, HighPingBox)) _viewModel.HighPingMs = val;
        else if (ReferenceEquals(sender, PrimaryActiveMetricBox)) _viewModel.PrimaryActiveMetric = val;
        else if (ReferenceEquals(sender, PrimaryInactiveMetricBox)) _viewModel.PrimaryInactiveMetric = val;
        else if (ReferenceEquals(sender, SecondaryActiveMetricBox)) _viewModel.SecondaryActiveMetric = val;
        else if (ReferenceEquals(sender, SecondaryInactiveMetricBox)) _viewModel.SecondaryInactiveMetric = val;
    }

    private void WifiSsidInput_GotFocus(object sender, RoutedEventArgs e)
    {
        UpdateWifiSuggestions(WifiSsidInput.Text);
        WifiSsidInput.IsSuggestionListOpen = true;
    }

    private void WifiSsidInput_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            UpdateWifiSuggestions(sender.Text);
        }
    }

    private void WifiSsidInput_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is WifiSuggestionItem chosen)
        {
            sender.Text = chosen.Ssid;
        }
        else if (args.SelectedItem is string chosenText)
        {
            sender.Text = chosenText;
        }
    }

    private void UpdateWifiSuggestions(string query)
    {
        if (_viewModel is null)
        {
            return;
        }

        WifiSsidInput.ItemsSource = _viewModel.GetWifiSuggestions(query);
    }

    private void AddWifiButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        (bool added, string? errorKey) = _viewModel.AddWifiSsid(WifiSsidInput.Text);
        if (added)
        {
            WifiSsidInput.Text = string.Empty;
            SetInlineError(WifiErrorText, null);
        }
        else
        {
            SetInlineError(WifiErrorText, errorKey);
        }
    }

    private void MoveWifiUp_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null || sender is not Button btn || btn.Tag is not string ssid)
        {
            return;
        }

        int idx = _viewModel.WifiPrioritySsids.IndexOf(ssid);
        _viewModel.MoveWifiSsidUp(idx);
    }

    private void MoveWifiDown_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null || sender is not Button btn || btn.Tag is not string ssid)
        {
            return;
        }

        int idx = _viewModel.WifiPrioritySsids.IndexOf(ssid);
        _viewModel.MoveWifiSsidDown(idx);
    }

    private void RemoveWifi_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null || sender is not Button btn || btn.Tag is not string ssid)
        {
            return;
        }

        int idx = _viewModel.WifiPrioritySsids.IndexOf(ssid);
        _viewModel.RemoveWifiSsid(idx);
    }

    private void WifiPriorityListView_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (_services is null || args.InRecycleQueue || args.ItemContainer.ContentTemplateRoot is not Grid grid)
        {
            return;
        }

        var buttons = grid.Children.OfType<Button>().ToList();
        if (buttons.Count >= 3)
        {
            AutomationProperties.SetName(buttons[0], _services.Localizer["Settings.WifiMoveUp"]);
            AutomationProperties.SetName(buttons[1], _services.Localizer["Settings.WifiMoveDown"]);
            AutomationProperties.SetName(buttons[2], _services.Localizer["Settings.WifiRemove"]);
        }

        if (args.Item is string ssid)
        {
            UpdateWifiRowVisual(grid, ssid);
        }
    }

    private void RefreshWifiRowVisuals()
    {
        for (int i = 0; i < WifiPriorityListView.Items.Count; i++)
        {
            if (WifiPriorityListView.ContainerFromIndex(i) is ListViewItem item &&
                item.ContentTemplateRoot is Grid grid &&
                item.Content is string ssid)
            {
                UpdateWifiRowVisual(grid, ssid);
            }
        }
    }

    private void UpdateWifiVisibilityHint()
    {
        if (_services is null || _viewModel is null)
        {
            return;
        }

        SetInlineError(WifiVisibilityHintText, _viewModel.WifiVisibilityHintKey);
    }

    private void UpdateWifiRowVisual(Grid grid, string ssid)
    {
        if (_services is null || _viewModel is null)
        {
            return;
        }

        Border? connectedBadge = grid.FindName("WifiConnectedBadge") as Border;
        TextBlock? connectedBadgeText = grid.FindName("WifiConnectedBadgeText") as TextBlock;
        StackPanel? signalPanel = grid.FindName("WifiSignalPanel") as StackPanel;
        TextBlock? signalPercentText = grid.FindName("WifiSignalPercentText") as TextBlock;
        TextBlock? notInRangeText = grid.FindName("WifiNotInRangeText") as TextBlock;
        Rectangle? bar1 = grid.FindName("SignalBar1") as Rectangle;
        Rectangle? bar2 = grid.FindName("SignalBar2") as Rectangle;
        Rectangle? bar3 = grid.FindName("SignalBar3") as Rectangle;
        Rectangle? bar4 = grid.FindName("SignalBar4") as Rectangle;

        if (connectedBadge is null || connectedBadgeText is null || signalPanel is null ||
            signalPercentText is null || notInRangeText is null)
        {
            return;
        }

        WifiRowStatus status = _viewModel.GetWifiRowStatus(ssid);
        switch (status.Kind)
        {
            case WifiRowStatusKind.Visible:
                notInRangeText.Visibility = Visibility.Collapsed;
                if (status.IsConnected)
                {
                    connectedBadgeText.Text = _services.Localizer["Settings.WifiConnectedBadge"];
                    connectedBadge.Visibility = Visibility.Visible;
                }
                else
                {
                    connectedBadge.Visibility = Visibility.Collapsed;
                }

                signalPercentText.Text = status.SignalPercentText;
                Brush signalBrush = GetSignalBrush(status.SignalPercent ?? 0);
                Rectangle?[] bars = [bar1, bar2, bar3, bar4];
                for (int i = 0; i < bars.Length; i++)
                {
                    if (bars[i] is { } bar)
                    {
                        bar.Fill = signalBrush;
                        bar.Opacity = i < status.SignalBars ? 1.0 : 0.25;
                    }
                }
                signalPanel.Visibility = Visibility.Visible;
                break;

            case WifiRowStatusKind.NotInRange:
                connectedBadge.Visibility = Visibility.Collapsed;
                signalPanel.Visibility = Visibility.Collapsed;
                notInRangeText.Text = _services.Localizer["Settings.WifiNotInRange"];
                notInRangeText.Visibility = Visibility.Visible;
                break;

            default:
                connectedBadge.Visibility = Visibility.Collapsed;
                signalPanel.Visibility = Visibility.Collapsed;
                notInRangeText.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private Brush GetSignalBrush(int signalPercent)
    {
        string key = signalPercent switch
        {
            >= 50 => "StatusHealthyBrush",
            >= 30 => "StatusDegradedBrush",
            _ => "StatusDownBrush"
        };

        if (Application.Current.Resources.TryGetValue(key, out object? res) && res is Brush brush)
        {
            return brush;
        }

        return (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
    }

    private void ProbeTargetInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            TryAddProbeTarget();
        }
    }

    private void AddProbeTargetButton_Click(object sender, RoutedEventArgs e) =>
        TryAddProbeTarget();

    private void TryAddProbeTarget()
    {
        if (_viewModel is null)
        {
            return;
        }

        (bool added, string? errorKey) = _viewModel.AddProbeTarget(ProbeTargetInput.Text);
        if (added)
        {
            ProbeTargetInput.Text = string.Empty;
            SetInlineError(ProbeTargetErrorText, _viewModel.ProbeTargetsErrorKey);
        }
        else
        {
            SetInlineError(ProbeTargetErrorText, errorKey);
        }
    }

    private void RemoveProbeTarget_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null || sender is not Button btn || btn.Tag is not string target)
        {
            return;
        }

        int idx = _viewModel.ProbeTargets.IndexOf(target);
        _viewModel.RemoveProbeTarget(idx);
    }

    private void ProbeTargetsListView_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (_services is null || args.ItemContainer.ContentTemplateRoot is not Grid grid)
        {
            return;
        }

        Button? removeButton = grid.Children.OfType<Button>().FirstOrDefault();
        if (removeButton is not null)
        {
            AutomationProperties.SetName(removeButton, _services.Localizer["Settings.ProbeTargetRemove"]);
        }
    }

    private void RestoreDefaultsButton_Click(object sender, RoutedEventArgs e)
    {
        RestoreDefaultsButton.Visibility = Visibility.Collapsed;
        RestoreConfirmPanel.Visibility = Visibility.Visible;
    }

    private void ConfirmRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        RestoreConfirmPanel.Visibility = Visibility.Collapsed;
        RestoreDefaultsButton.Visibility = Visibility.Visible;

        _viewModel?.RestoreDefaults();
        SyncAllControlsFromViewModel();
    }

    private void CancelRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        RestoreConfirmPanel.Visibility = Visibility.Collapsed;
        RestoreDefaultsButton.Visibility = Visibility.Visible;
    }

    private void DiscardButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel?.Discard();
        SyncAllControlsFromViewModel();
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (await _viewModel.SaveAsync())
        {
            // The widget stays open across a save, so it is told directly.
            App.CurrentApp?.Services.NotifyHighPingLimitSaved((int)_viewModel.HighPingMs);
            App.CurrentApp?.Services.SummaryStore.SetTsundereQuotesEnabled(_viewModel.TsundereQuotes);
            // Language and quotes also drive the tray's menu and toasts.
            TrayLink.NotifySettingsChanged();
        }

        SyncAllControlsFromViewModel();
    }
}
