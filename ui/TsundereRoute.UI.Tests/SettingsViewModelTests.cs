using System.Globalization;
using System.Text.Json;
using TsundereRoute.UI.Core.Localization;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using TsundereRoute.UI.Core.Settings;
using Xunit;

using TsundereRoute.UI.Core.Dashboard;
using TsundereRoute.UI.Core.Tray;
using TsundereRoute.UI.Core.Widget;

namespace TsundereRoute.UI.Tests;

public sealed class SettingsViewModelTests
{
    [Fact]
    public void PresetMapping_BalancedMatchesGoDefaults_AndDetectsCustom()
    {
        Assert.Equal(2000, SensitivityPresets.Balanced.ProbeIntervalMs);
        Assert.Equal(1500, SensitivityPresets.Balanced.ProbeTimeoutMs);
        Assert.Equal(3, SensitivityPresets.Balanced.FailoverThreshold);
        Assert.Equal(2, SensitivityPresets.Balanced.RecoveryThreshold);
        Assert.Equal(3, SensitivityPresets.Balanced.WifiFailoverThreshold);

        Assert.Equal(
            SensitivityPresetKind.Balanced,
            SensitivityPresets.Detect(2000, 1500, 3, 2, 3));

        Assert.Equal(
            SensitivityPresetKind.Relaxed,
            SensitivityPresets.Detect(
                SensitivityPresets.Relaxed.ProbeIntervalMs,
                SensitivityPresets.Relaxed.ProbeTimeoutMs,
                SensitivityPresets.Relaxed.FailoverThreshold,
                SensitivityPresets.Relaxed.RecoveryThreshold,
                SensitivityPresets.Relaxed.WifiFailoverThreshold));

        Assert.Equal(
            SensitivityPresetKind.Sensitive,
            SensitivityPresets.Detect(
                SensitivityPresets.Sensitive.ProbeIntervalMs,
                SensitivityPresets.Sensitive.ProbeTimeoutMs,
                SensitivityPresets.Sensitive.FailoverThreshold,
                SensitivityPresets.Sensitive.RecoveryThreshold,
                SensitivityPresets.Sensitive.WifiFailoverThreshold));

        Assert.Equal(
            SensitivityPresetKind.Custom,
            SensitivityPresets.Detect(2500, 1500, 3, 2, 3));
    }

    [Fact]
    public async Task ViewModel_PresetSelectionUpdatesNumbers_AndEditingNumbersUpdatesPreset()
    {
        FakeSettingsApiClient api = new();
        SettingsViewModel vm = new(api, new Localizer());
        await vm.LoadAsync();

        Assert.Equal(SensitivityPresetKind.Balanced, vm.SensitivityPreset);

        vm.SensitivityPreset = SensitivityPresetKind.Sensitive;
        Assert.Equal(SensitivityPresets.Sensitive.ProbeIntervalMs, vm.ProbeIntervalMs);
        Assert.Equal(SensitivityPresets.Sensitive.ProbeTimeoutMs, vm.ProbeTimeoutMs);
        Assert.Equal(SensitivityPresets.Sensitive.FailoverThreshold, vm.FailoverThreshold);
        Assert.Equal(SensitivityPresets.Sensitive.RecoveryThreshold, vm.RecoveryThreshold);
        Assert.Equal(SensitivityPresets.Sensitive.WifiFailoverThreshold, vm.WifiFailoverThreshold);
        Assert.True(vm.IsDirty);

        vm.ProbeIntervalMs = 2222;
        Assert.Equal(SensitivityPresetKind.Custom, vm.SensitivityPreset);
    }

    [Theory]
    [InlineData("1.1.1.1", true)]
    [InlineData("1.1.1.1:53", true)]
    [InlineData("dns.google", true)]
    [InlineData("dns.google:853", true)]
    [InlineData("[2606:4700:4700::1111]:53", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("1.1.1.1:0", false)]
    [InlineData("1.1.1.1:70000", false)]
    [InlineData("1.1.1.1:abc", false)]
    [InlineData("bad host:53", false)]
    [InlineData("-bad.host", false)]
    public void Validation_ProbeTargetSyntax(string input, bool expectedValid)
    {
        (bool isValid, _, _) = SettingsValidator.ValidateProbeTarget(input);
        Assert.Equal(expectedValid, isValid);
    }

    [Fact]
    public async Task Validation_AdaptersMustDiffer_AndRangesBlockSave()
    {
        FakeSettingsApiClient api = new();
        SettingsViewModel vm = new(api, new Localizer());
        await vm.LoadAsync();

        Assert.False(vm.HasValidationErrors);

        // Same adapter (case-insensitive)
        vm.SecondaryAdapter = "ethernet";
        Assert.Equal("Settings.Error.AdaptersMustDiffer", vm.AdaptersErrorKey);
        Assert.True(vm.HasValidationErrors);
        Assert.False(vm.CanSave);

        vm.SecondaryAdapter = "Wi-Fi";
        Assert.Null(vm.AdaptersErrorKey);
        Assert.False(vm.HasValidationErrors);

        // Out-of-range numeric value
        vm.ProbeIntervalMs = 100;
        Assert.NotNull(vm.ProbeIntervalErrorKey);
        Assert.True(vm.HasValidationErrors);
        Assert.False(vm.CanSave);

        // NaN (cleared NumberBox)
        vm.ProbeIntervalMs = double.NaN;
        Assert.NotNull(vm.ProbeIntervalErrorKey);
        Assert.False(vm.CanSave);

        // Restore valid value
        vm.ProbeIntervalMs = 2000;
        Assert.Null(vm.ProbeIntervalErrorKey);
        Assert.False(vm.HasValidationErrors);
    }

    [Fact]
    public async Task DirtyTracking_EditAndRevertBecomesClean_AndModeIsImmediate()
    {
        FakeSettingsApiClient api = new();
        SettingsViewModel vm = new(api, new Localizer());
        await vm.LoadAsync();

        Assert.False(vm.IsDirty);

        vm.EnableWindowsToast = false;
        Assert.True(vm.IsDirty);
        Assert.True(vm.CanSave);

        vm.EnableWindowsToast = true;
        Assert.False(vm.IsDirty);
        Assert.False(vm.CanSave);

        // Mode applies immediately without marking dirty
        (bool ok, _) = await vm.SetModeImmediateAsync(LinkMode.ForceSecondary);
        Assert.True(ok);
        Assert.Equal(LinkMode.ForceSecondary, vm.Mode);
        Assert.Equal(LinkMode.ForceSecondary, api.LastModeSet);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task WifiPriorityList_AddNoDuplicates_ReorderAndRemove()
    {
        FakeSettingsApiClient api = new();
        SettingsViewModel vm = new(api, new Localizer());
        await vm.LoadAsync();

        (bool added1, _) = vm.AddWifiSsid("  Office_WiFi  ");
        Assert.True(added1);
        Assert.Equal(["Office_WiFi"], vm.WifiPrioritySsids);

        (bool dup, string? dupErr) = vm.AddWifiSsid("Office_WiFi");
        Assert.False(dup);
        Assert.Equal("Settings.Error.WifiSsidDuplicate", dupErr);

        (bool added2, _) = vm.AddWifiSsid("Home_WiFi");
        Assert.True(added2);
        Assert.Equal(["Office_WiFi", "Home_WiFi"], vm.WifiPrioritySsids);

        vm.MoveWifiSsidUp(1);
        Assert.Equal(["Home_WiFi", "Office_WiFi"], vm.WifiPrioritySsids);

        vm.MoveWifiSsidDown(0);
        Assert.Equal(["Office_WiFi", "Home_WiFi"], vm.WifiPrioritySsids);

        vm.RemoveWifiSsid(0);
        Assert.Equal(["Home_WiFi"], vm.WifiPrioritySsids);
    }

    [Fact]
    public async Task AdapterOptions_DisableOtherSide_AndKeepMissingAdapter()
    {
        FakeSettingsApiClient api = new()
        {
            ConfigToReturn = new AppConfig
            {
                PrimaryAdapter = "OldEthernet",
                SecondaryAdapter = "Wi-Fi",
                ProbeTargets = ["1.1.1.1:53"]
            },
            AdaptersToReturn =
            [
                new AdapterInfo { Name = "Ethernet", Description = "Realtek", Type = "ethernet", Status = "up", Ipv4 = ["192.168.1.10"] },
                new AdapterInfo { Name = "Wi-Fi", Description = "Intel Wi-Fi", Type = "wifi", Status = "up", Ipv4 = ["192.168.1.20"] }
            ]
        };

        SettingsViewModel vm = new(api, new Localizer());
        await vm.LoadAsync();

        Assert.True(vm.PrimaryAdapterMissing);
        Assert.False(vm.SecondaryAdapterMissing);

        AdapterOption? missingPrimary = vm.PrimaryAdapterOptions.FirstOrDefault(a => a.Name == "OldEthernet");
        Assert.NotNull(missingPrimary);
        Assert.True(missingPrimary.IsMissing);

        // Wi-Fi is selected as Secondary, so it must be disabled in PrimaryAdapterOptions
        AdapterOption? wifiInPrimary = vm.PrimaryAdapterOptions.FirstOrDefault(a => a.Name == "Wi-Fi");
        Assert.NotNull(wifiInPrimary);
        Assert.False(wifiInPrimary.IsEnabled);
    }

    [Fact]
    public async Task NonePrimary_LoadsWithoutWarningOrError_AndStaysEmpty()
    {
        FakeSettingsApiClient api = new()
        {
            ConfigToReturn = new AppConfig
            {
                PrimaryAdapter = string.Empty,
                SecondaryAdapter = "Wi-Fi",
                ProbeTargets = ["1.1.1.1:53"]
            },
            AdaptersToReturn = [new AdapterInfo { Name = "Wi-Fi", Type = "wifi", Status = "up" }]
        };

        SettingsViewModel vm = new(api, new Localizer());
        await vm.LoadAsync();

        Assert.Equal(string.Empty, vm.PrimaryAdapter);
        Assert.False(vm.PrimaryAdapterMissing);
        Assert.Null(vm.AdaptersErrorKey);
        Assert.True(Assert.Single(vm.SecondaryAdapterOptions).IsEnabled);

        // Restoring defaults on a PC without Ethernet keeps None.
        vm.RestoreDefaults();
        Assert.Equal(string.Empty, vm.PrimaryAdapter);
    }

    [Fact]
    public async Task ChoosingNonePrimary_SavesEmptyString()
    {
        FakeSettingsApiClient api = new()
        {
            ConfigToReturn = new AppConfig
            {
                PrimaryAdapter = "Ethernet",
                SecondaryAdapter = "Wi-Fi",
                ProbeTargets = ["1.1.1.1:53"]
            }
        };

        SettingsViewModel vm = new(api, new Localizer());
        await vm.LoadAsync();
        vm.PrimaryAdapter = string.Empty;

        Assert.True(vm.IsDirty);
        Assert.True(await vm.SaveAsync());
        Assert.Equal(string.Empty, api.LastSavedConfig!.PrimaryAdapter);
        Assert.Contains("\"primary_adapter\":\"\"", System.Text.Json.JsonSerializer.Serialize(api.LastSavedConfig));
    }

    [Theory]
    [InlineData("", "Wi-Fi", null)]
    [InlineData("", "", "Settings.Error.SecondaryAdapterRequired")]
    [InlineData("Wi-Fi", "wi-fi", "Settings.Error.AdaptersMustDiffer")]
    public void ValidateAdapters_AllowsNoPrimary(string primary, string secondary, string? expected) =>
        Assert.Equal(expected, SettingsValidator.ValidateAdapters(primary, secondary));

    [Fact]
    public void WifiOnly_IsNotPresentedAsFailover()
    {
        SummarySnapshot summary = new()
        {
            WifiOnly = true,
            ActiveLink = ActiveLinkKind.Secondary,
            SecondaryName = "Wi-Fi",
            SecondaryState = ProbeStateKind.Healthy
        };
        Localizer loc = new();

        Assert.Equal(string.Empty, DashboardFormatting.BuildFailoverReason(loc, summary));
        Assert.Equal(TrayIconState.Ok, TrayPresentation.Build(summary, connected: true, isAdmin: true, loc).State);
        Assert.False(WidgetPresentation.MapVisualState(summary, ConnectionState.Connected).IsFailoverActive);
    }

    [Fact]
    public async Task SaveRoundTrip_PreservesUntouchedAndUnknownFields()
    {
        string rawJson = """
            {
              "listen_addr": "127.0.0.1:9999",
              "primary_adapter": "Ethernet",
              "secondary_adapter": "Wi-Fi",
              "probe_targets": ["1.1.1.1:53"],
              "probe_interval_ms": 2000,
              "probe_timeout_ms": 1500,
              "failover_threshold": 3,
              "recovery_threshold": 2,
              "primary_active_metric": 10,
              "primary_inactive_metric": 50,
              "secondary_active_metric": 15,
              "secondary_inactive_metric": 60,
              "wifi_failover_threshold": 3,
              "wifi_roam_cooldown_sec": 30,
              "toast_cooldown_sec": 60,
              "failover_policy": "auto",
              "enable_windows_toast": true,
              "notify_on_recovery": true,
              "auto_connect_fallback_wifi": true,
              "auto_wifi_roaming": true,
              "wifi_priority_ssids": [],
              "language": "",
              "mode": "auto",
              "future_flag": "keep-me",
              "pingmon": {
                "autostart": false,
                "interval_ms": 500,
                "timeout_ms": 500,
                "source": "primary",
                "retention_min": 120,
                "stats_window_sec": 600,
                "log_mode": "all",
                "log_dir": "C:\\logs",
                "log_retention_days": 7,
                "log_max_mb": 50,
                "active_preset": "Custom",
                "presets": [{ "name": "Custom", "targets": ["8.8.8.8"] }]
              }
            }
            """;

        AppConfig loaded = JsonSerializer.Deserialize<AppConfig>(rawJson)!;
        FakeSettingsApiClient api = new() { ConfigToReturn = loaded };
        SettingsViewModel vm = new(api, new Localizer());
        await vm.LoadAsync();

        vm.EnableWindowsToast = false;
        bool saved = await vm.SaveAsync();
        Assert.True(saved);
        Assert.NotNull(api.LastSavedConfig);
        Assert.Equal("127.0.0.1:9999", api.LastSavedConfig.ListenAddr);
        Assert.False(api.LastSavedConfig.PingMon.Autostart);
        Assert.Equal(120, api.LastSavedConfig.PingMon.RetentionMin);
        Assert.Equal("C:\\logs", api.LastSavedConfig.PingMon.LogDir);
        Assert.NotNull(api.LastSavedConfig.ExtensionData);
        Assert.True(api.LastSavedConfig.ExtensionData.TryGetValue("future_flag", out JsonElement flag));
        Assert.Equal("keep-me", flag.GetString());
        Assert.False(vm.IsDirty);

        Assert.Equal(100, vm.HighPingMs);
        vm.HighPingMs = 19;
        Assert.Equal("Settings.Error.RangeHighPing", vm.HighPingErrorKey);
        Assert.False(vm.CanSave);
        vm.HighPingMs = 250;
        Assert.True(vm.CanSave);
        Assert.True(await vm.SaveAsync());
        Assert.Equal(250, api.LastSavedConfig.PingMon.HighPingMs);
        Assert.Equal("C:\\logs", api.LastSavedConfig.PingMon.LogDir);
    }

    [Fact]
    public async Task LoadConfigWithNullLists_NormalizesToEmptyAndPopulatesViewModel()
    {
        string rawJson = """
            {
              "listen_addr": "127.0.0.1:9099",
              "primary_adapter": "Ethernet",
              "secondary_adapter": "Wi-Fi",
              "fallback_ssids": null,
              "probe_targets": null,
              "probe_interval_ms": 2000,
              "probe_timeout_ms": 1500,
              "failover_threshold": 3,
              "recovery_threshold": 2,
              "primary_active_metric": 10,
              "primary_inactive_metric": 50,
              "secondary_active_metric": 15,
              "secondary_inactive_metric": 60,
              "wifi_priority_ssids": null,
              "failover_policy": "auto",
              "language": null,
              "mode": "auto",
              "pingmon": {
                "active_preset": "Default",
                "presets": [{ "name": "Default", "targets": null }]
              }
            }
            """;

        AppConfig loaded = JsonSerializer.Deserialize<AppConfig>(rawJson)!;
        Assert.NotNull(loaded.WifiPrioritySsids);
        Assert.NotNull(loaded.ProbeTargets);
        Assert.NotNull(loaded.PingMon.Presets[0].Targets);

        FakeSettingsApiClient api = new() { ConfigToReturn = loaded };
        SettingsViewModel vm = new(api, new Localizer());
        await vm.LoadAsync();

        Assert.True(vm.IsLoaded);
        Assert.Null(vm.LoadError);
        Assert.Empty(vm.WifiPrioritySsids);
        Assert.Empty(vm.ProbeTargets);
        Assert.Equal(2, vm.PrimaryAdapterOptions.Count);
        Assert.Equal(2, vm.SecondaryAdapterOptions.Count);
        Assert.Equal(["Office_WiFi", "Home_WiFi"], vm.AvailableWifiProfiles);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task LoadAsync_FailuresAreIsolatedPerSection()
    {
        // 1. Config fails -> adapters and Wi-Fi profiles still populate
        FakeSettingsApiClient configFailApi = new()
        {
            ConfigException = new InvalidOperationException("config boom")
        };
        SettingsViewModel vm1 = new(configFailApi, new Localizer());
        await vm1.LoadAsync();

        Assert.False(vm1.IsLoaded);
        Assert.Equal("config boom", vm1.LoadError);
        Assert.Null(vm1.AdaptersLoadError);
        Assert.Null(vm1.WifiProfilesLoadError);
        Assert.Equal(2, vm1.PrimaryAdapterOptions.Count);
        Assert.Equal(["Office_WiFi", "Home_WiFi"], vm1.AvailableWifiProfiles);

        // 2. Adapters fail -> config and Wi-Fi profiles still populate
        FakeSettingsApiClient adaptersFailApi = new()
        {
            AdaptersException = new InvalidOperationException("adapters boom")
        };
        SettingsViewModel vm2 = new(adaptersFailApi, new Localizer());
        await vm2.LoadAsync();

        Assert.True(vm2.IsLoaded);
        Assert.Null(vm2.LoadError);
        Assert.Equal("adapters boom", vm2.AdaptersLoadError);
        Assert.Null(vm2.WifiProfilesLoadError);
        Assert.False(vm2.PrimaryAdapterMissing);
        Assert.Equal(["Office_WiFi", "Home_WiFi"], vm2.AvailableWifiProfiles);

        // 3. Wi-Fi profiles fail -> config and adapters still populate
        FakeSettingsApiClient profilesFailApi = new()
        {
            WifiProfilesException = new InvalidOperationException("wifi boom")
        };
        SettingsViewModel vm3 = new(profilesFailApi, new Localizer());
        await vm3.LoadAsync();

        Assert.True(vm3.IsLoaded);
        Assert.Null(vm3.LoadError);
        Assert.Null(vm3.AdaptersLoadError);
        Assert.Equal("wifi boom", vm3.WifiProfilesLoadError);
        Assert.Empty(vm3.AvailableWifiProfiles);
        Assert.Equal(2, vm3.PrimaryAdapterOptions.Count);
    }

    [Fact]
    public async Task LanguageSwitch_IndonesianToSystemDefaultOnEnUs_UpdatesLive()
    {
        Localizer localizer = new(osCultureProvider: () => new CultureInfo("en-US"));
        FakeSettingsApiClient api = new()
        {
            ConfigToReturn = new AppConfig
            {
                PrimaryAdapter = "Ethernet",
                SecondaryAdapter = "Wi-Fi",
                ProbeTargets = ["1.1.1.1:53"],
                Language = "id"
            }
        };

        SettingsViewModel vm = new(api, localizer);
        await vm.LoadAsync();

        Assert.Equal("id", localizer.CurrentLanguage);
        Assert.Equal("Pengaturan", localizer["Nav.Settings"]);
        Assert.Equal("Dasbor", localizer["Nav.Dashboard"]);
        Assert.Equal("Kabel", localizer["Widget.LinkKind.Cable"]);

        int languageChangedCount = 0;
        localizer.LanguageChanged += (_, _) => languageChangedCount++;

        // Switch from Indonesian back to System default ("")
        vm.Language = string.Empty;

        Assert.Equal(1, languageChangedCount);
        Assert.Equal(string.Empty, localizer.ConfiguredLanguage);
        Assert.Equal("en", localizer.CurrentLanguage);
        Assert.Equal("Settings", localizer["Nav.Settings"]);
        Assert.Equal("Dashboard", localizer["Nav.Dashboard"]);
        Assert.Equal("Cable", localizer["Widget.LinkKind.Cable"]);
        Assert.Equal("System default", localizer["Settings.LanguageAuto"]);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task AdapterDropdowns_HideVirtual_UntilShowAll_AndKeepConfiguredVirtual()
    {
        FakeSettingsApiClient api = new()
        {
            ConfigToReturn = new AppConfig
            {
                PrimaryAdapter = "Ethernet",
                SecondaryAdapter = "Wi-Fi",
                ProbeTargets = ["1.1.1.1:53"]
            },
            AdaptersToReturn =
            [
                new AdapterInfo { Name = "Ethernet", Description = "Realtek", Type = "ethernet", Status = "up" },
                new AdapterInfo { Name = "Wi-Fi", Description = "Intel Wi-Fi", Type = "wifi", Status = "up" },
                new AdapterInfo { Name = "Wi-Fi Direct Virtual", Description = "Microsoft Wi-Fi Direct", Type = "wifi", Status = "down", Virtual = true },
                new AdapterInfo { Name = "vEthernet (Default Switch)", Description = "Hyper-V", Type = "other", Status = "up", Virtual = true }
            ]
        };

        SettingsViewModel vm = new(api, new Localizer());
        await vm.LoadAsync();

        Assert.False(vm.ShowAllAdapters);
        Assert.Equal(["Ethernet", "Wi-Fi"], vm.PrimaryAdapterOptions.Select(o => o.Name).ToArray());

        vm.ShowAllAdapters = true;
        Assert.Equal(4, vm.PrimaryAdapterOptions.Count);
        Assert.Equal(4, vm.SecondaryAdapterOptions.Count);

        vm.ShowAllAdapters = false;
        Assert.Equal(2, vm.PrimaryAdapterOptions.Count);

        // A configured virtual adapter is always listed, even with show-all off.
        vm.SecondaryAdapter = "vEthernet (Default Switch)";
        Assert.Contains(vm.SecondaryAdapterOptions, o => o.Name == "vEthernet (Default Switch)");
        Assert.DoesNotContain(vm.SecondaryAdapterOptions, o => o.Name == "Wi-Fi Direct Virtual");
    }

    [Fact]
    public async Task WifiNetworks_LoadsAndRefreshesVisibilityHint()
    {
        FakeSettingsApiClient api = new()
        {
            WifiNetworksToReturn = new WifiNetworksResponse
            {
                VisibilityUnavailable = false,
                Networks =
                [
                    new VisibleWifiNetwork { Ssid = "Office_WiFi", SignalPercent = 78, HasProfile = true, Connected = true }
                ]
            }
        };

        SettingsViewModel vm = new(api, new Localizer());
        await vm.LoadAsync();

        Assert.Null(vm.WifiVisibilityHintKey);
        WifiRowStatus row = vm.GetWifiRowStatus("Office_WiFi");
        Assert.True(row.ShowSignal);
        Assert.True(row.IsConnected);
        Assert.Equal(4, row.SignalBars);

        api.WifiNetworksToReturn = new WifiNetworksResponse
        {
            VisibilityUnavailable = true,
            Reason = "location_denied"
        };
        await vm.RefreshWifiNetworksAsync();

        Assert.Equal("Settings.WifiSignalUnavailableLocation", vm.WifiVisibilityHintKey);
        Assert.Equal(WifiRowStatusKind.Unavailable, vm.GetWifiRowStatus("Office_WiFi").Kind);
    }

    private sealed class FakeSettingsApiClient : IApiClient
    {
        public AppConfig ConfigToReturn { get; set; } = new()
        {
            PrimaryAdapter = "Ethernet",
            SecondaryAdapter = "Wi-Fi",
            ProbeTargets = ["1.1.1.1:53", "8.8.8.8:53", "9.9.9.9:53"]
        };

        public IReadOnlyList<AdapterInfo> AdaptersToReturn { get; set; } =
        [
            new AdapterInfo { Name = "Ethernet", Description = "Realtek", Type = "ethernet", Status = "up", Ipv4 = ["192.168.1.10"] },
            new AdapterInfo { Name = "Wi-Fi", Description = "Intel Wi-Fi", Type = "wifi", Status = "up", Ipv4 = ["192.168.1.20"] }
        ];

        public IReadOnlyList<string> WifiProfilesToReturn { get; set; } = ["Office_WiFi", "Home_WiFi"];
        public WifiNetworksResponse WifiNetworksToReturn { get; set; } = new();

        public Exception? ConfigException { get; set; }
        public Exception? AdaptersException { get; set; }
        public Exception? WifiProfilesException { get; set; }
        public Exception? WifiNetworksException { get; set; }

        public AppConfig? LastSavedConfig { get; private set; }
        public string? LastModeSet { get; private set; }

        public Task<AppConfig> GetConfigAsync(CancellationToken ct = default) =>
            ConfigException is not null
                ? Task.FromException<AppConfig>(ConfigException)
                : Task.FromResult(ConfigToReturn.Clone());

        public Task<AppConfig> SaveConfigAsync(AppConfig config, CancellationToken ct = default)
        {
            LastSavedConfig = config.Clone();
            ConfigToReturn = config.Clone();
            return Task.FromResult(ConfigToReturn.Clone());
        }

        public Task<IReadOnlyList<AdapterInfo>> GetAdaptersAsync(CancellationToken ct = default) =>
            AdaptersException is not null
                ? Task.FromException<IReadOnlyList<AdapterInfo>>(AdaptersException)
                : Task.FromResult(AdaptersToReturn);

        public Task<IReadOnlyList<string>> GetWifiProfilesAsync(CancellationToken ct = default) =>
            WifiProfilesException is not null
                ? Task.FromException<IReadOnlyList<string>>(WifiProfilesException)
                : Task.FromResult(WifiProfilesToReturn);

        public Task<WifiNetworksResponse> GetWifiNetworksAsync(CancellationToken ct = default) =>
            WifiNetworksException is not null
                ? Task.FromException<WifiNetworksResponse>(WifiNetworksException)
                : Task.FromResult(WifiNetworksToReturn);

        public Task<SummarySnapshot> SetModeAsync(string mode, CancellationToken ct = default)
        {
            LastModeSet = mode;
            return Task.FromResult(new SummarySnapshot { Mode = mode });
        }

        public Task<HealthResponse> GetHealthAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<SummarySnapshot> GetSummaryAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EngineStatus> GetStatusAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EngineStatus> SwitchModeAsync(string mode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ActionResponse> ExecuteActionAsync(string cmd, string? ssid = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<WifiConnectResponse> ConnectWifiAsync(string? profile, string? ssid = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ClearEventsResponse> ClearEventsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PingMonStatus> GetPingMonStatusAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<double[]>> GetPingMonHistoryAsync(string target, long? sinceMs = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PingMonStatus> StartPingMonAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PingMonStatus> StopPingMonAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PingMonConfig> GetPingMonConfigAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PingMonConfig> SavePingMonConfigAsync(PingMonConfig config, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PingMonConfig> SavePingMonPresetAsync(string name, IReadOnlyList<string>? targets = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<PingMonConfig> DeletePingMonPresetAsync(string name, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<string> ExportPingMonCsvAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TraceStatus> StartTraceAsync(TraceStartRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TraceStatus> StopTraceAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<TraceStatus> GetTraceStatusAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<HistoryResponse> GetHistoryAsync(int days = 7, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
