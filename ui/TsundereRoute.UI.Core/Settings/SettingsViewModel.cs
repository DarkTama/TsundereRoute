using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Widget;

namespace TsundereRoute.UI.Core.Settings;

public sealed class SettingsViewModel : ObservableObject
{
    private static readonly string[] DefaultProbeTargets = ["1.1.1.1:53", "8.8.8.8:53", "9.9.9.9:53"];

    private readonly IApiClient _apiClient;
    private readonly ILocalizer _localizer;

    private AppConfig? _originalConfig;
    private IReadOnlyList<AdapterInfo> _adapters = [];
    private WifiNetworksResponse? _wifiNetworks;
    private bool _isBatchUpdating;

    private bool _isLoaded;
    private bool _isLoading;
    private bool _isSaving;
    private string? _loadError;
    private string? _adaptersLoadError;
    private string? _wifiProfilesLoadError;
    private string? _saveError;
    private bool _saveSucceeded;

    // General
    private string _language;
    private bool _enableWindowsToast = true;
    private bool _notifyOnRecovery = true;
    private bool _tsundereQuotes = true;

    // Connections
    private string _primaryAdapter = "Ethernet";
    private string _secondaryAdapter = "Wi-Fi";
    private bool _primaryAdapterMissing;
    private bool _showAllAdapters;
    private bool _secondaryAdapterMissing;
    private bool _autoConnectFallbackWifi = true;
    private bool _autoWifiRoaming = true;

    // Failover behaviour
    private string _mode = LinkMode.Auto;
    private bool _isUpdatingMode;
    private string _failoverPolicy = FailoverPolicyKind.Auto;
    private double _probeIntervalMs = SensitivityPresets.Balanced.ProbeIntervalMs;
    private double _probeTimeoutMs = SensitivityPresets.Balanced.ProbeTimeoutMs;
    private double _failoverThreshold = SensitivityPresets.Balanced.FailoverThreshold;
    private double _recoveryThreshold = SensitivityPresets.Balanced.RecoveryThreshold;
    private double _wifiFailoverThreshold = SensitivityPresets.Balanced.WifiFailoverThreshold;
    private double _wifiRoamCooldownSec = 30;
    private double _toastCooldownSec = 60;
    private double _highPingMs = HighPingThreshold.DefaultMs;
    private double _primaryActiveMetric = 10;
    private double _primaryInactiveMetric = 50;
    private double _secondaryActiveMetric = 15;
    private double _secondaryInactiveMetric = 60;

    public SettingsViewModel(IApiClient apiClient, ILocalizer localizer)
    {
        _apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _language = _localizer.ConfiguredLanguage;

        WifiPrioritySsids.CollectionChanged += (_, _) => OnEditableCollectionChanged();
        ProbeTargets.CollectionChanged += (_, _) => OnEditableCollectionChanged();
    }

    public ObservableCollection<AdapterOption> PrimaryAdapterOptions { get; } = [];
    public ObservableCollection<AdapterOption> SecondaryAdapterOptions { get; } = [];
    public ObservableCollection<string> WifiPrioritySsids { get; } = [];
    public ObservableCollection<string> AvailableWifiProfiles { get; } = [];
    public ObservableCollection<string> ProbeTargets { get; } = [];

    public bool IsLoaded
    {
        get => _isLoaded;
        private set
        {
            if (SetProperty(ref _isLoaded, value))
            {
                OnPropertyChanged(nameof(CanSave));
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (SetProperty(ref _isSaving, value))
            {
                OnPropertyChanged(nameof(CanSave));
            }
        }
    }

    public string? LoadError
    {
        get => _loadError;
        private set => SetProperty(ref _loadError, value);
    }

    public string? AdaptersLoadError
    {
        get => _adaptersLoadError;
        private set => SetProperty(ref _adaptersLoadError, value);
    }

    public string? WifiProfilesLoadError
    {
        get => _wifiProfilesLoadError;
        private set => SetProperty(ref _wifiProfilesLoadError, value);
    }

    public WifiNetworksResponse? WifiNetworks
    {
        get => _wifiNetworks;
        private set
        {
            if (SetProperty(ref _wifiNetworks, value))
            {
                OnPropertyChanged(nameof(WifiVisibilityHintKey));
            }
        }
    }

    public string? WifiVisibilityHintKey => WifiNetworkPresentation.GetUnavailableHintKey(_wifiNetworks);

    public WifiRowStatus GetWifiRowStatus(string? ssid) =>
        WifiNetworkPresentation.MapRow(ssid, _wifiNetworks);

    public IReadOnlyList<WifiSuggestionItem> GetWifiSuggestions(string? query) =>
        WifiNetworkPresentation.BuildSuggestions(AvailableWifiProfiles, WifiPrioritySsids, query, _wifiNetworks);

    public string? SaveError
    {
        get => _saveError;
        private set => SetProperty(ref _saveError, value);
    }

    public bool SaveSucceeded
    {
        get => _saveSucceeded;
        set => SetProperty(ref _saveSucceeded, value);
    }

    public string Language
    {
        get => _language;
        set
        {
            string normalized = value ?? string.Empty;
            bool changed = SetProperty(ref _language, normalized);
            _localizer.SetLanguage(normalized);
            if (changed)
            {
                NotifyDirtyChanged();
            }
        }
    }

    public bool EnableWindowsToast
    {
        get => _enableWindowsToast;
        set
        {
            if (SetProperty(ref _enableWindowsToast, value))
            {
                NotifyDirtyChanged();
            }
        }
    }

    public bool NotifyOnRecovery
    {
        get => _notifyOnRecovery;
        set
        {
            if (SetProperty(ref _notifyOnRecovery, value))
            {
                NotifyDirtyChanged();
            }
        }
    }

    public bool TsundereQuotes
    {
        get => _tsundereQuotes;
        set
        {
            if (SetProperty(ref _tsundereQuotes, value))
            {
                NotifyDirtyChanged();
            }
        }
    }

    public string PrimaryAdapter
    {
        get => _primaryAdapter;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _primaryAdapter, normalized))
            {
                if (!_isBatchUpdating)
                {
                    RebuildAdapterOptions();
                }

                OnPropertyChanged(nameof(AdaptersErrorKey));
                NotifyValidationAndDirty();
            }
        }
    }

    public string SecondaryAdapter
    {
        get => _secondaryAdapter;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _secondaryAdapter, normalized))
            {
                if (!_isBatchUpdating)
                {
                    RebuildAdapterOptions();
                }

                OnPropertyChanged(nameof(AdaptersErrorKey));
                NotifyValidationAndDirty();
            }
        }
    }

    /// <summary>Lists virtual and tunnel adapters in the adapter dropdowns. Not saved to the config.</summary>
    public bool ShowAllAdapters
    {
        get => _showAllAdapters;
        set
        {
            if (SetProperty(ref _showAllAdapters, value))
            {
                RebuildAdapterOptions();
            }
        }
    }

    public bool PrimaryAdapterMissing
    {
        get => _primaryAdapterMissing;
        private set => SetProperty(ref _primaryAdapterMissing, value);
    }

    public bool SecondaryAdapterMissing
    {
        get => _secondaryAdapterMissing;
        private set => SetProperty(ref _secondaryAdapterMissing, value);
    }

    public bool AutoConnectFallbackWifi
    {
        get => _autoConnectFallbackWifi;
        set
        {
            if (SetProperty(ref _autoConnectFallbackWifi, value))
            {
                NotifyDirtyChanged();
            }
        }
    }

    public bool AutoWifiRoaming
    {
        get => _autoWifiRoaming;
        set
        {
            if (SetProperty(ref _autoWifiRoaming, value))
            {
                NotifyDirtyChanged();
            }
        }
    }

    public string Mode
    {
        get => _mode;
        set => SetProperty(ref _mode, value);
    }

    public bool IsUpdatingMode
    {
        get => _isUpdatingMode;
        private set => SetProperty(ref _isUpdatingMode, value);
    }

    public string FailoverPolicy
    {
        get => _failoverPolicy;
        set
        {
            string normalized = value == FailoverPolicyKind.AskFirst
                ? FailoverPolicyKind.AskFirst
                : FailoverPolicyKind.Auto;
            if (SetProperty(ref _failoverPolicy, normalized))
            {
                NotifyDirtyChanged();
            }
        }
    }

    public SensitivityPresetKind SensitivityPreset
    {
        get
        {
            if (!SettingsValidator.IsValidIntegerInRange(_probeIntervalMs, SettingsRanges.ProbeIntervalMsMin, SettingsRanges.ProbeIntervalMsMax) ||
                !SettingsValidator.IsValidIntegerInRange(_probeTimeoutMs, SettingsRanges.ProbeTimeoutMsMin, SettingsRanges.ProbeTimeoutMsMax) ||
                !SettingsValidator.IsValidIntegerInRange(_failoverThreshold, SettingsRanges.ThresholdMin, SettingsRanges.ThresholdMax) ||
                !SettingsValidator.IsValidIntegerInRange(_recoveryThreshold, SettingsRanges.ThresholdMin, SettingsRanges.ThresholdMax) ||
                !SettingsValidator.IsValidIntegerInRange(_wifiFailoverThreshold, SettingsRanges.ThresholdMin, SettingsRanges.ThresholdMax))
            {
                return SensitivityPresetKind.Custom;
            }

            return SensitivityPresets.Detect(
                (int)_probeIntervalMs,
                (int)_probeTimeoutMs,
                (int)_failoverThreshold,
                (int)_recoveryThreshold,
                (int)_wifiFailoverThreshold);
        }
        set
        {
            SensitivityValues? values = SensitivityPresets.GetValues(value);
            if (values is null)
            {
                return;
            }

            _isBatchUpdating = true;
            try
            {
                ProbeIntervalMs = values.ProbeIntervalMs;
                ProbeTimeoutMs = values.ProbeTimeoutMs;
                FailoverThreshold = values.FailoverThreshold;
                RecoveryThreshold = values.RecoveryThreshold;
                WifiFailoverThreshold = values.WifiFailoverThreshold;
            }
            finally
            {
                _isBatchUpdating = false;
            }

            OnPropertyChanged(nameof(SensitivityPreset));
            NotifyValidationAndDirty();
        }
    }

    public double ProbeIntervalMs
    {
        get => _probeIntervalMs;
        set
        {
            if (SetProperty(ref _probeIntervalMs, value))
            {
                OnPropertyChanged(nameof(ProbeIntervalErrorKey));
                if (!_isBatchUpdating)
                {
                    OnPropertyChanged(nameof(SensitivityPreset));
                    NotifyValidationAndDirty();
                }
            }
        }
    }

    public double ProbeTimeoutMs
    {
        get => _probeTimeoutMs;
        set
        {
            if (SetProperty(ref _probeTimeoutMs, value))
            {
                OnPropertyChanged(nameof(ProbeTimeoutErrorKey));
                if (!_isBatchUpdating)
                {
                    OnPropertyChanged(nameof(SensitivityPreset));
                    NotifyValidationAndDirty();
                }
            }
        }
    }

    public double FailoverThreshold
    {
        get => _failoverThreshold;
        set
        {
            if (SetProperty(ref _failoverThreshold, value))
            {
                OnPropertyChanged(nameof(FailoverThresholdErrorKey));
                if (!_isBatchUpdating)
                {
                    OnPropertyChanged(nameof(SensitivityPreset));
                    NotifyValidationAndDirty();
                }
            }
        }
    }

    public double RecoveryThreshold
    {
        get => _recoveryThreshold;
        set
        {
            if (SetProperty(ref _recoveryThreshold, value))
            {
                OnPropertyChanged(nameof(RecoveryThresholdErrorKey));
                if (!_isBatchUpdating)
                {
                    OnPropertyChanged(nameof(SensitivityPreset));
                    NotifyValidationAndDirty();
                }
            }
        }
    }

    public double WifiFailoverThreshold
    {
        get => _wifiFailoverThreshold;
        set
        {
            if (SetProperty(ref _wifiFailoverThreshold, value))
            {
                OnPropertyChanged(nameof(WifiFailoverThresholdErrorKey));
                if (!_isBatchUpdating)
                {
                    OnPropertyChanged(nameof(SensitivityPreset));
                    NotifyValidationAndDirty();
                }
            }
        }
    }

    public double WifiRoamCooldownSec
    {
        get => _wifiRoamCooldownSec;
        set
        {
            if (SetProperty(ref _wifiRoamCooldownSec, value))
            {
                OnPropertyChanged(nameof(WifiRoamCooldownErrorKey));
                NotifyValidationAndDirty();
            }
        }
    }

    public double ToastCooldownSec
    {
        get => _toastCooldownSec;
        set
        {
            if (SetProperty(ref _toastCooldownSec, value))
            {
                OnPropertyChanged(nameof(ToastCooldownErrorKey));
                NotifyValidationAndDirty();
            }
        }
    }

    /// <summary>pingmon.high_ping_ms: the limit Ping Tracer and the widget mark in orange.</summary>
    public double HighPingMs
    {
        get => _highPingMs;
        set
        {
            if (SetProperty(ref _highPingMs, value))
            {
                OnPropertyChanged(nameof(HighPingErrorKey));
                NotifyValidationAndDirty();
            }
        }
    }

    public double PrimaryActiveMetric
    {
        get => _primaryActiveMetric;
        set
        {
            if (SetProperty(ref _primaryActiveMetric, value))
            {
                OnPropertyChanged(nameof(PrimaryActiveMetricErrorKey));
                NotifyValidationAndDirty();
            }
        }
    }

    public double PrimaryInactiveMetric
    {
        get => _primaryInactiveMetric;
        set
        {
            if (SetProperty(ref _primaryInactiveMetric, value))
            {
                OnPropertyChanged(nameof(PrimaryInactiveMetricErrorKey));
                NotifyValidationAndDirty();
            }
        }
    }

    public double SecondaryActiveMetric
    {
        get => _secondaryActiveMetric;
        set
        {
            if (SetProperty(ref _secondaryActiveMetric, value))
            {
                OnPropertyChanged(nameof(SecondaryActiveMetricErrorKey));
                NotifyValidationAndDirty();
            }
        }
    }

    public double SecondaryInactiveMetric
    {
        get => _secondaryInactiveMetric;
        set
        {
            if (SetProperty(ref _secondaryInactiveMetric, value))
            {
                OnPropertyChanged(nameof(SecondaryInactiveMetricErrorKey));
                NotifyValidationAndDirty();
            }
        }
    }

    public string? AdaptersErrorKey =>
        SettingsValidator.ValidateAdapters(_primaryAdapter, _secondaryAdapter);

    public string? ProbeTargetsErrorKey =>
        ProbeTargets.Count == 0 ? "Settings.Error.ProbeTargetsRequired" : null;

    public string? ProbeIntervalErrorKey =>
        SettingsValidator.IsValidIntegerInRange(_probeIntervalMs, SettingsRanges.ProbeIntervalMsMin, SettingsRanges.ProbeIntervalMsMax)
            ? null
            : "Settings.Error.RangeProbeInterval";

    public string? ProbeTimeoutErrorKey =>
        SettingsValidator.IsValidIntegerInRange(_probeTimeoutMs, SettingsRanges.ProbeTimeoutMsMin, SettingsRanges.ProbeTimeoutMsMax)
            ? null
            : "Settings.Error.RangeProbeTimeout";

    public string? FailoverThresholdErrorKey =>
        SettingsValidator.IsValidIntegerInRange(_failoverThreshold, SettingsRanges.ThresholdMin, SettingsRanges.ThresholdMax)
            ? null
            : "Settings.Error.RangeThreshold";

    public string? RecoveryThresholdErrorKey =>
        SettingsValidator.IsValidIntegerInRange(_recoveryThreshold, SettingsRanges.ThresholdMin, SettingsRanges.ThresholdMax)
            ? null
            : "Settings.Error.RangeThreshold";

    public string? WifiFailoverThresholdErrorKey =>
        SettingsValidator.IsValidIntegerInRange(_wifiFailoverThreshold, SettingsRanges.ThresholdMin, SettingsRanges.ThresholdMax)
            ? null
            : "Settings.Error.RangeThreshold";

    public string? WifiRoamCooldownErrorKey =>
        SettingsValidator.IsValidIntegerInRange(_wifiRoamCooldownSec, SettingsRanges.WifiRoamCooldownSecMin, SettingsRanges.WifiRoamCooldownSecMax)
            ? null
            : "Settings.Error.RangeWifiRoamCooldown";

    public string? ToastCooldownErrorKey =>
        SettingsValidator.IsValidIntegerInRange(_toastCooldownSec, SettingsRanges.ToastCooldownSecMin, SettingsRanges.ToastCooldownSecMax)
            ? null
            : "Settings.Error.RangeToastCooldown";

    public string? HighPingErrorKey =>
        SettingsValidator.IsValidIntegerInRange(_highPingMs, SettingsRanges.HighPingMsMin, SettingsRanges.HighPingMsMax)
            ? null
            : "Settings.Error.RangeHighPing";

    public string? PrimaryActiveMetricErrorKey =>
        SettingsValidator.IsValidIntegerInRange(_primaryActiveMetric, SettingsRanges.MetricMin, SettingsRanges.MetricMax)
            ? null
            : "Settings.Error.RangeMetric";

    public string? PrimaryInactiveMetricErrorKey =>
        SettingsValidator.IsValidIntegerInRange(_primaryInactiveMetric, SettingsRanges.MetricMin, SettingsRanges.MetricMax)
            ? null
            : "Settings.Error.RangeMetric";

    public string? SecondaryActiveMetricErrorKey =>
        SettingsValidator.IsValidIntegerInRange(_secondaryActiveMetric, SettingsRanges.MetricMin, SettingsRanges.MetricMax)
            ? null
            : "Settings.Error.RangeMetric";

    public string? SecondaryInactiveMetricErrorKey =>
        SettingsValidator.IsValidIntegerInRange(_secondaryInactiveMetric, SettingsRanges.MetricMin, SettingsRanges.MetricMax)
            ? null
            : "Settings.Error.RangeMetric";

    public bool HasValidationErrors =>
        AdaptersErrorKey is not null ||
        ProbeTargetsErrorKey is not null ||
        ProbeIntervalErrorKey is not null ||
        ProbeTimeoutErrorKey is not null ||
        FailoverThresholdErrorKey is not null ||
        RecoveryThresholdErrorKey is not null ||
        WifiFailoverThresholdErrorKey is not null ||
        WifiRoamCooldownErrorKey is not null ||
        ToastCooldownErrorKey is not null ||
        HighPingErrorKey is not null ||
        PrimaryActiveMetricErrorKey is not null ||
        PrimaryInactiveMetricErrorKey is not null ||
        SecondaryActiveMetricErrorKey is not null ||
        SecondaryInactiveMetricErrorKey is not null;

    public bool IsDirty => ComputeIsDirty();

    public bool CanSave => IsLoaded && IsDirty && !HasValidationErrors && !IsSaving;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (IsLoading)
        {
            return;
        }

        IsLoading = true;
        LoadError = null;
        AdaptersLoadError = null;
        WifiProfilesLoadError = null;
        SaveError = null;

        try
        {
            Task<LoadPartResult<AppConfig>> configTask = FetchPartAsync(() => _apiClient.GetConfigAsync(ct));
            Task<LoadPartResult<IReadOnlyList<AdapterInfo>>> adaptersTask = FetchPartAsync(() => _apiClient.GetAdaptersAsync(ct));
            Task<LoadPartResult<IReadOnlyList<string>>> profilesTask = FetchPartAsync(() => _apiClient.GetWifiProfilesAsync(ct));
            Task<LoadPartResult<WifiNetworksResponse>> networksTask = FetchPartAsync(() => _apiClient.GetWifiNetworksAsync(ct));

            await Task.WhenAll(configTask, adaptersTask, profilesTask, networksTask);

            LoadPartResult<AppConfig> configResult = await configTask;
            LoadPartResult<IReadOnlyList<AdapterInfo>> adaptersResult = await adaptersTask;
            LoadPartResult<IReadOnlyList<string>> profilesResult = await profilesTask;
            LoadPartResult<WifiNetworksResponse> networksResult = await networksTask;

            if (ct.IsCancellationRequested ||
                configResult.Error is OperationCanceledException ||
                adaptersResult.Error is OperationCanceledException ||
                profilesResult.Error is OperationCanceledException ||
                networksResult.Error is OperationCanceledException)
            {
                return;
            }

            if (configResult.Error is BackendNotRunningException &&
                !adaptersResult.Succeeded &&
                !profilesResult.Succeeded)
            {
                IsLoaded = false;
                LoadError = null; // Handled globally by MainWindow ConnectionInfoBar
                WifiNetworks = null;
                return;
            }

            _isBatchUpdating = true;
            try
            {
                if (profilesResult.Succeeded)
                {
                    AvailableWifiProfiles.Clear();
                    foreach (string profile in profilesResult.Value ?? [])
                    {
                        if (!string.IsNullOrWhiteSpace(profile) && !AvailableWifiProfiles.Contains(profile, StringComparer.Ordinal))
                        {
                            AvailableWifiProfiles.Add(profile);
                        }
                    }
                }
                else if (profilesResult.Error is not null && profilesResult.Error is not BackendNotRunningException)
                {
                    WifiProfilesLoadError = profilesResult.Error.Message;
                }

                if (adaptersResult.Succeeded)
                {
                    _adapters = adaptersResult.Value ?? [];
                }
                else if (adaptersResult.Error is not null)
                {
                    _adapters = [];
                    if (adaptersResult.Error is not BackendNotRunningException)
                    {
                        AdaptersLoadError = adaptersResult.Error.Message;
                    }
                }

                if (configResult.Succeeded && configResult.Value is { } loaded)
                {
                    _originalConfig = loaded.Clone();
                    ApplyConfigToFields(_originalConfig);
                    Mode = string.IsNullOrWhiteSpace(_originalConfig.Mode) ? LinkMode.Auto : _originalConfig.Mode;
                    IsLoaded = true;
                }
                else
                {
                    _originalConfig = null;
                    IsLoaded = false;
                    if (configResult.Error is not null && configResult.Error is not BackendNotRunningException)
                    {
                        LoadError = configResult.Error.Message;
                    }
                }

                RebuildAdapterOptions();
                ApplyWifiNetworksResult(networksResult);
            }
            finally
            {
                _isBatchUpdating = false;
            }

            OnPropertyChanged(nameof(SensitivityPreset));
            NotifyValidationAndDirty();
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task RefreshWifiNetworksAsync(CancellationToken ct = default)
    {
        LoadPartResult<WifiNetworksResponse> result = await FetchPartAsync(() => _apiClient.GetWifiNetworksAsync(ct));
        if (ct.IsCancellationRequested || result.Error is OperationCanceledException)
        {
            return;
        }

        ApplyWifiNetworksResult(result);
    }

    private void ApplyWifiNetworksResult(LoadPartResult<WifiNetworksResponse> result)
    {
        if (result.Succeeded)
        {
            WifiNetworks = result.Value ?? new WifiNetworksResponse();
        }
        else if (result.Error is BackendNotRunningException)
        {
            WifiNetworks = null;
        }
        else if (result.Error is not null)
        {
            WifiNetworks = new WifiNetworksResponse
            {
                VisibilityUnavailable = true,
                Reason = "unavailable"
            };
        }
    }

    public async Task<bool> SaveAsync(CancellationToken ct = default)
    {
        if (!CanSave || _originalConfig is null)
        {
            return false;
        }

        IsSaving = true;
        SaveError = null;
        SaveSucceeded = false;

        try
        {
            AppConfig payload = BuildSavePayload(_originalConfig);
            AppConfig saved = await _apiClient.SaveConfigAsync(payload, ct);

            _originalConfig = saved.Clone();
            _isBatchUpdating = true;
            try
            {
                ApplyConfigToFields(_originalConfig);
                RebuildAdapterOptions();
            }
            finally
            {
                _isBatchUpdating = false;
            }

            SaveSucceeded = true;
            OnPropertyChanged(nameof(SensitivityPreset));
            NotifyValidationAndDirty();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SaveError = ex.Message;
            return false;
        }
        finally
        {
            IsSaving = false;
        }
    }

    public void Discard()
    {
        if (_originalConfig is null)
        {
            return;
        }

        SaveError = null;
        SaveSucceeded = false;

        _isBatchUpdating = true;
        try
        {
            ApplyConfigToFields(_originalConfig);
            RebuildAdapterOptions();
        }
        finally
        {
            _isBatchUpdating = false;
        }

        OnPropertyChanged(nameof(SensitivityPreset));
        NotifyValidationAndDirty();
    }

    public void RestoreDefaults()
    {
        SaveError = null;
        SaveSucceeded = false;

        _isBatchUpdating = true;
        try
        {
            Language = string.Empty;
            EnableWindowsToast = true;
            NotifyOnRecovery = true;
            TsundereQuotes = true;
            // Same rule as the backend's first run: no Ethernet port, no primary.
            bool noEthernet = _adapters.Any() && !_adapters.Any(a =>
                !a.Virtual && string.Equals(a.Type, "ethernet", StringComparison.OrdinalIgnoreCase));
            PrimaryAdapter = noEthernet ? string.Empty : "Ethernet";
            SecondaryAdapter = "Wi-Fi";
            AutoConnectFallbackWifi = true;
            AutoWifiRoaming = true;
            FailoverPolicy = FailoverPolicyKind.Auto;

            WifiPrioritySsids.Clear();

            ProbeTargets.Clear();
            foreach (string target in DefaultProbeTargets)
            {
                ProbeTargets.Add(target);
            }

            ProbeIntervalMs = SensitivityPresets.Balanced.ProbeIntervalMs;
            ProbeTimeoutMs = SensitivityPresets.Balanced.ProbeTimeoutMs;
            FailoverThreshold = SensitivityPresets.Balanced.FailoverThreshold;
            RecoveryThreshold = SensitivityPresets.Balanced.RecoveryThreshold;
            WifiFailoverThreshold = SensitivityPresets.Balanced.WifiFailoverThreshold;
            WifiRoamCooldownSec = 30;
            ToastCooldownSec = 60;
            HighPingMs = HighPingThreshold.DefaultMs;
            PrimaryActiveMetric = 10;
            PrimaryInactiveMetric = 50;
            SecondaryActiveMetric = 15;
            SecondaryInactiveMetric = 60;

            RebuildAdapterOptions();
        }
        finally
        {
            _isBatchUpdating = false;
        }

        OnPropertyChanged(nameof(SensitivityPreset));
        NotifyValidationAndDirty();
    }

    public async Task<(bool Success, string? ErrorMessage)> SetModeImmediateAsync(string newMode, CancellationToken ct = default)
    {
        if (string.Equals(_mode, newMode, StringComparison.Ordinal))
        {
            return (true, null);
        }

        string previousMode = _mode;
        IsUpdatingMode = true;
        Mode = newMode;

        try
        {
            SummarySnapshot snapshot = await _apiClient.SetModeAsync(newMode, ct);
            Mode = snapshot.Mode;
            if (_originalConfig is not null)
            {
                _originalConfig.Mode = snapshot.Mode;
            }

            return (true, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Mode = previousMode;
            return (false, ex.Message);
        }
        finally
        {
            IsUpdatingMode = false;
        }
    }

    public (bool Added, string? ErrorKey) AddWifiSsid(string? rawSsid)
    {
        string trimmed = rawSsid?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            return (false, "Settings.Error.WifiSsidEmpty");
        }

        if (WifiPrioritySsids.Contains(trimmed, StringComparer.Ordinal))
        {
            return (false, "Settings.Error.WifiSsidDuplicate");
        }

        WifiPrioritySsids.Add(trimmed);
        return (true, null);
    }

    public void RemoveWifiSsid(int index)
    {
        if (index >= 0 && index < WifiPrioritySsids.Count)
        {
            WifiPrioritySsids.RemoveAt(index);
        }
    }

    public void MoveWifiSsidUp(int index)
    {
        if (index > 0 && index < WifiPrioritySsids.Count)
        {
            WifiPrioritySsids.Move(index, index - 1);
        }
    }

    public void MoveWifiSsidDown(int index)
    {
        if (index >= 0 && index < WifiPrioritySsids.Count - 1)
        {
            WifiPrioritySsids.Move(index, index + 1);
        }
    }

    public (bool Added, string? ErrorKey) AddProbeTarget(string? rawTarget)
    {
        (bool isValid, string? errorKey, string normalized) = SettingsValidator.ValidateProbeTarget(rawTarget);
        if (!isValid)
        {
            return (false, errorKey);
        }

        if (ProbeTargets.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            return (false, "Settings.Error.ProbeTargetDuplicate");
        }

        ProbeTargets.Add(normalized);
        return (true, null);
    }

    public void RemoveProbeTarget(int index)
    {
        if (index >= 0 && index < ProbeTargets.Count)
        {
            ProbeTargets.RemoveAt(index);
        }
    }

    private static async Task<LoadPartResult<T>> FetchPartAsync<T>(Func<Task<T>> loader)
    {
        try
        {
            T value = await loader();
            return new LoadPartResult<T>(value, null);
        }
        catch (Exception ex)
        {
            return new LoadPartResult<T>(default, ex);
        }
    }

    private readonly record struct LoadPartResult<T>(T? Value, Exception? Error)
    {
        public bool Succeeded => Error is null;
    }

    private void ApplyConfigToFields(AppConfig cfg)
    {
        Language = cfg.Language ?? string.Empty;
        EnableWindowsToast = cfg.EnableWindowsToast;
        NotifyOnRecovery = cfg.NotifyOnRecovery;
        TsundereQuotes = cfg.TsundereQuotes;
        PrimaryAdapter = cfg.PrimaryAdapter ?? string.Empty;
        SecondaryAdapter = cfg.SecondaryAdapter ?? string.Empty;
        AutoConnectFallbackWifi = cfg.AutoConnectFallbackWifi;
        AutoWifiRoaming = cfg.AutoWifiRoaming;
        FailoverPolicy = cfg.FailoverPolicy;

        WifiPrioritySsids.Clear();
        foreach (string ssid in cfg.WifiPrioritySsids ?? [])
        {
            if (!string.IsNullOrWhiteSpace(ssid))
            {
                WifiPrioritySsids.Add(ssid);
            }
        }

        ProbeTargets.Clear();
        foreach (string target in cfg.ProbeTargets ?? [])
        {
            if (!string.IsNullOrWhiteSpace(target))
            {
                ProbeTargets.Add(target);
            }
        }

        ProbeIntervalMs = cfg.ProbeIntervalMs;
        ProbeTimeoutMs = cfg.ProbeTimeoutMs;
        FailoverThreshold = cfg.FailoverThreshold;
        RecoveryThreshold = cfg.RecoveryThreshold;
        WifiFailoverThreshold = cfg.WifiFailoverThreshold;
        WifiRoamCooldownSec = cfg.WifiRoamCooldownSec;
        ToastCooldownSec = cfg.ToastCooldownSec;
        HighPingMs = cfg.PingMon.HighPingMs;
        PrimaryActiveMetric = cfg.PrimaryActiveMetric;
        PrimaryInactiveMetric = cfg.PrimaryInactiveMetric;
        SecondaryActiveMetric = cfg.SecondaryActiveMetric;
        SecondaryInactiveMetric = cfg.SecondaryInactiveMetric;
    }

    private AppConfig BuildSavePayload(AppConfig baseline)
    {
        AppConfig cfg = baseline.Clone();
        cfg.Language = _language;
        cfg.EnableWindowsToast = _enableWindowsToast;
        cfg.NotifyOnRecovery = _notifyOnRecovery;
        cfg.TsundereQuotes = _tsundereQuotes;
        cfg.PrimaryAdapter = _primaryAdapter.Trim();
        cfg.SecondaryAdapter = _secondaryAdapter.Trim();
        cfg.AutoConnectFallbackWifi = _autoConnectFallbackWifi;
        cfg.AutoWifiRoaming = _autoWifiRoaming;
        cfg.WifiPrioritySsids = [.. WifiPrioritySsids];
        cfg.FailoverPolicy = _failoverPolicy;
        cfg.ProbeTargets = [.. ProbeTargets];
        cfg.ProbeIntervalMs = (int)_probeIntervalMs;
        cfg.ProbeTimeoutMs = (int)_probeTimeoutMs;
        cfg.FailoverThreshold = (int)_failoverThreshold;
        cfg.RecoveryThreshold = (int)_recoveryThreshold;
        cfg.WifiFailoverThreshold = (int)_wifiFailoverThreshold;
        cfg.WifiRoamCooldownSec = (int)_wifiRoamCooldownSec;
        cfg.ToastCooldownSec = (int)_toastCooldownSec;
        cfg.PingMon.HighPingMs = (int)_highPingMs;
        cfg.PrimaryActiveMetric = (int)_primaryActiveMetric;
        cfg.PrimaryInactiveMetric = (int)_primaryInactiveMetric;
        cfg.SecondaryActiveMetric = (int)_secondaryActiveMetric;
        cfg.SecondaryInactiveMetric = (int)_secondaryInactiveMetric;
        return cfg;
    }

    private void RebuildAdapterOptions()
    {
        bool primaryMissing = false;
        bool secondaryMissing = false;
        bool canDetectMissing = IsLoaded && string.IsNullOrEmpty(AdaptersLoadError);

        PrimaryAdapterOptions.Clear();
        SecondaryAdapterOptions.Clear();

        if (!string.IsNullOrWhiteSpace(_primaryAdapter) &&
            !_adapters.Any(a => string.Equals(a.Name, _primaryAdapter, StringComparison.OrdinalIgnoreCase)))
        {
            if (canDetectMissing)
            {
                primaryMissing = true;
                PrimaryAdapterOptions.Add(AdapterOption.CreateMissing(
                    _primaryAdapter,
                    isEnabled: !string.Equals(_primaryAdapter, _secondaryAdapter, StringComparison.OrdinalIgnoreCase)));
            }
            else if (!string.IsNullOrEmpty(AdaptersLoadError) && IsLoaded)
            {
                PrimaryAdapterOptions.Add(AdapterOption.FromAdapterInfo(
                    new AdapterInfo { Name = _primaryAdapter },
                    isEnabled: !string.Equals(_primaryAdapter, _secondaryAdapter, StringComparison.OrdinalIgnoreCase)));
            }
        }

        if (!string.IsNullOrWhiteSpace(_secondaryAdapter) &&
            !_adapters.Any(a => string.Equals(a.Name, _secondaryAdapter, StringComparison.OrdinalIgnoreCase)))
        {
            if (canDetectMissing)
            {
                secondaryMissing = true;
                SecondaryAdapterOptions.Add(AdapterOption.CreateMissing(
                    _secondaryAdapter,
                    isEnabled: !string.Equals(_secondaryAdapter, _primaryAdapter, StringComparison.OrdinalIgnoreCase)));
            }
            else if (!string.IsNullOrEmpty(AdaptersLoadError) && IsLoaded)
            {
                SecondaryAdapterOptions.Add(AdapterOption.FromAdapterInfo(
                    new AdapterInfo { Name = _secondaryAdapter },
                    isEnabled: !string.Equals(_secondaryAdapter, _primaryAdapter, StringComparison.OrdinalIgnoreCase)));
            }
        }

        IReadOnlyList<AdapterInfo> visibleAdapters = AdapterVisibility.Filter(
            _adapters,
            ShowAllAdapters,
            _primaryAdapter,
            _secondaryAdapter);

        foreach (AdapterInfo adapter in visibleAdapters)
        {
            PrimaryAdapterOptions.Add(AdapterOption.FromAdapterInfo(
                adapter,
                isEnabled: !string.Equals(adapter.Name, _secondaryAdapter, StringComparison.OrdinalIgnoreCase)));

            SecondaryAdapterOptions.Add(AdapterOption.FromAdapterInfo(
                adapter,
                isEnabled: !string.Equals(adapter.Name, _primaryAdapter, StringComparison.OrdinalIgnoreCase)));
        }

        PrimaryAdapterMissing = primaryMissing;
        SecondaryAdapterMissing = secondaryMissing;
    }

    private bool ComputeIsDirty()
    {
        if (_originalConfig is null)
        {
            return false;
        }

        return !string.Equals(_language, _originalConfig.Language ?? string.Empty, StringComparison.Ordinal) ||
               _enableWindowsToast != _originalConfig.EnableWindowsToast ||
               _notifyOnRecovery != _originalConfig.NotifyOnRecovery ||
               _tsundereQuotes != _originalConfig.TsundereQuotes ||
               !string.Equals(_primaryAdapter, _originalConfig.PrimaryAdapter, StringComparison.Ordinal) ||
               !string.Equals(_secondaryAdapter, _originalConfig.SecondaryAdapter, StringComparison.Ordinal) ||
               _autoConnectFallbackWifi != _originalConfig.AutoConnectFallbackWifi ||
               _autoWifiRoaming != _originalConfig.AutoWifiRoaming ||
               !string.Equals(_failoverPolicy, _originalConfig.FailoverPolicy, StringComparison.Ordinal) ||
               !WifiPrioritySsids.SequenceEqual(_originalConfig.WifiPrioritySsids ?? [], StringComparer.Ordinal) ||
               !ProbeTargets.SequenceEqual(_originalConfig.ProbeTargets ?? [], StringComparer.Ordinal) ||
               !EqualsDouble(_probeIntervalMs, _originalConfig.ProbeIntervalMs) ||
               !EqualsDouble(_probeTimeoutMs, _originalConfig.ProbeTimeoutMs) ||
               !EqualsDouble(_failoverThreshold, _originalConfig.FailoverThreshold) ||
               !EqualsDouble(_recoveryThreshold, _originalConfig.RecoveryThreshold) ||
               !EqualsDouble(_wifiFailoverThreshold, _originalConfig.WifiFailoverThreshold) ||
               !EqualsDouble(_wifiRoamCooldownSec, _originalConfig.WifiRoamCooldownSec) ||
               !EqualsDouble(_toastCooldownSec, _originalConfig.ToastCooldownSec) ||
               !EqualsDouble(_highPingMs, _originalConfig.PingMon.HighPingMs) ||
               !EqualsDouble(_primaryActiveMetric, _originalConfig.PrimaryActiveMetric) ||
               !EqualsDouble(_primaryInactiveMetric, _originalConfig.PrimaryInactiveMetric) ||
               !EqualsDouble(_secondaryActiveMetric, _originalConfig.SecondaryActiveMetric) ||
               !EqualsDouble(_secondaryInactiveMetric, _originalConfig.SecondaryInactiveMetric);
    }

    private static bool EqualsDouble(double current, int original) =>
        !double.IsNaN(current) && Math.Abs(current - original) < 0.0001;

    private void OnEditableCollectionChanged()
    {
        if (_isBatchUpdating)
        {
            return;
        }

        OnPropertyChanged(nameof(ProbeTargetsErrorKey));
        NotifyValidationAndDirty();
    }

    private void NotifyDirtyChanged()
    {
        if (_isBatchUpdating)
        {
            return;
        }

        SaveSucceeded = false;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanSave));
    }

    private void NotifyValidationAndDirty()
    {
        if (_isBatchUpdating)
        {
            return;
        }

        SaveSucceeded = false;
        OnPropertyChanged(nameof(HasValidationErrors));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanSave));
    }
}
