package config

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"sync"
)

// DefaultConfigFileName is the standard configuration file name
const DefaultConfigFileName = "tsundereroute.json"

// Config holds runtime configuration for TsundereRoute
type Config struct {
	mu sync.RWMutex

	// ListenAddr is the HTTP server address (e.g. 127.0.0.1:9099)
	ListenAddr string `json:"listen_addr"`

	// PrimaryAdapter is the preferred network adapter name (e.g. "Ethernet" or "Ethernet 2")
	PrimaryAdapter string `json:"primary_adapter"`

	// SecondaryAdapter is the fallback network adapter name (e.g. "Wi-Fi")
	SecondaryAdapter string `json:"secondary_adapter"`

	// FallbackSSIDs lists Wi-Fi profiles/SSIDs to trigger connect when failing over
	FallbackSSIDs []string `json:"fallback_ssids"`

	// ProbeTargets are host:port or IP targets dialed to check health (e.g. "1.1.1.1:53", "8.8.8.8:53")
	ProbeTargets []string `json:"probe_targets"`

	// ProbeIntervalMs is the delay in ms between consecutive probe cycles
	ProbeIntervalMs int `json:"probe_interval_ms"`

	// ProbeTimeoutMs is the timeout in ms for probing a target
	ProbeTimeoutMs int `json:"probe_timeout_ms"`

	// FailoverThreshold is the number of consecutive failed probes before failover
	FailoverThreshold int `json:"failover_threshold"`

	// RecoveryThreshold is the number of consecutive successful probes before failing back
	RecoveryThreshold int `json:"recovery_threshold"`

	// PrimaryActiveMetric is the interface metric assigned to primary adapter when active (lower = higher priority)
	PrimaryActiveMetric int `json:"primary_active_metric"`

	// PrimaryInactiveMetric is the interface metric assigned to primary adapter when failed/standby
	PrimaryInactiveMetric int `json:"primary_inactive_metric"`

	// SecondaryActiveMetric is the interface metric assigned to secondary adapter when active
	SecondaryActiveMetric int `json:"secondary_active_metric"`

	// SecondaryInactiveMetric is the interface metric assigned to secondary adapter when standby
	SecondaryInactiveMetric int `json:"secondary_inactive_metric"`

	// AutoFailover determines if the failover engine runs automatically
	AutoFailover bool `json:"auto_failover"`

	// AutoConnectFallbackWifi determines if TsundereRoute should attempt connecting to fallback SSIDs
	AutoConnectFallbackWifi bool `json:"auto_connect_fallback_wifi"`

	// AutoWifiRoaming enables automatic roaming between Wi-Fi SSIDs when the active Wi-Fi is unresponsive
	AutoWifiRoaming bool `json:"auto_wifi_roaming"`

	// WifiPrioritySSIDs is an ordered list of preferred SSIDs (e.g. ["Office_WiFi", "Home_WiFi", "My_Phone_Hotspot"])
	WifiPrioritySSIDs []string `json:"wifi_priority_ssids"`

	// WifiFailoverThreshold is the consecutive probe failures on Wi-Fi before roaming
	WifiFailoverThreshold int `json:"wifi_failover_threshold"`

	// WifiRoamCooldownSec is the cooldown seconds between Wi-Fi roaming switches to prevent flapping
	WifiRoamCooldownSec int `json:"wifi_roam_cooldown_sec"`

	// PingMon configures the monitoring-only Ping Tracer feature
	PingMon PingMonConfig `json:"pingmon"`

	// FailoverPolicy sets behavior when primary fails: "auto" (immediate switch) or "ask_first" (interactive prompt)
	FailoverPolicy string `json:"failover_policy"`

	// EnableWindowsToast toggles native Windows toast notifications
	EnableWindowsToast bool `json:"enable_windows_toast"`

	// ToastCooldownSec is minimum interval in seconds between toast notifications
	ToastCooldownSec int `json:"toast_cooldown_sec"`

	// NotifyOnRecovery determines if a notification is sent when primary link recovers
	NotifyOnRecovery bool `json:"notify_on_recovery"`
}

// DefaultConfig returns sensible default configurations
func DefaultConfig() *Config {
	return &Config{
		ListenAddr:              "127.0.0.1:9099",
		PrimaryAdapter:          "Ethernet",
		SecondaryAdapter:        "Wi-Fi",
		FallbackSSIDs:           []string{"My_Phone_Hotspot", "Mobile Hotspot", "Hotspot"},
		ProbeTargets:            []string{"1.1.1.1:53", "8.8.8.8:53", "9.9.9.9:53"},
		ProbeIntervalMs:         2000,
		ProbeTimeoutMs:          1500,
		FailoverThreshold:       3,
		RecoveryThreshold:       2,
		PrimaryActiveMetric:     10,
		PrimaryInactiveMetric:   50,
		SecondaryActiveMetric:   15,
		SecondaryInactiveMetric: 60,
		AutoFailover:            true,
		AutoConnectFallbackWifi: true,
		AutoWifiRoaming:         true,
		WifiPrioritySSIDs:       []string{"Office_WiFi", "Home_WiFi", "My_Phone_Hotspot"},
		WifiFailoverThreshold:   3,
		WifiRoamCooldownSec:     30,
		PingMon:                 DefaultPingMon(),
		FailoverPolicy:          "auto",
		EnableWindowsToast:      true,
		ToastCooldownSec:        60,
		NotifyOnRecovery:        true,
	}
}

// Clone returns a shallow-to-medium clone of the config under read lock
func (c *Config) Clone() *Config {
	c.mu.RLock()
	defer c.mu.RUnlock()

	return &Config{
		ListenAddr:              c.ListenAddr,
		PrimaryAdapter:          c.PrimaryAdapter,
		SecondaryAdapter:        c.SecondaryAdapter,
		FallbackSSIDs:           append([]string(nil), c.FallbackSSIDs...),
		ProbeTargets:            append([]string(nil), c.ProbeTargets...),
		ProbeIntervalMs:         c.ProbeIntervalMs,
		ProbeTimeoutMs:          c.ProbeTimeoutMs,
		FailoverThreshold:       c.FailoverThreshold,
		RecoveryThreshold:       c.RecoveryThreshold,
		PrimaryActiveMetric:     c.PrimaryActiveMetric,
		PrimaryInactiveMetric:   c.PrimaryInactiveMetric,
		SecondaryActiveMetric:   c.SecondaryActiveMetric,
		SecondaryInactiveMetric: c.SecondaryInactiveMetric,
		AutoFailover:            c.AutoFailover,
		AutoConnectFallbackWifi: c.AutoConnectFallbackWifi,
		AutoWifiRoaming:         c.AutoWifiRoaming,
		WifiPrioritySSIDs:       append([]string(nil), c.WifiPrioritySSIDs...),
		WifiFailoverThreshold:   c.WifiFailoverThreshold,
		WifiRoamCooldownSec:     c.WifiRoamCooldownSec,
		PingMon:                 c.PingMon.Clone(),
		FailoverPolicy:          c.FailoverPolicy,
		EnableWindowsToast:      c.EnableWindowsToast,
		ToastCooldownSec:        c.ToastCooldownSec,
		NotifyOnRecovery:        c.NotifyOnRecovery,
	}
}

// UpdateFrom safely copies fields from another config
func (c *Config) UpdateFrom(newCfg *Config) error {
	// Backward compatibility: clients that predate pingmon omit the section.
	if len(newCfg.PingMon.Presets) == 0 {
		newCfg.PingMon = c.PingMonSnapshot()
	}
	if err := newCfg.Validate(); err != nil {
		return err
	}

	c.mu.Lock()
	defer c.mu.Unlock()

	c.ListenAddr = newCfg.ListenAddr
	c.PrimaryAdapter = newCfg.PrimaryAdapter
	c.SecondaryAdapter = newCfg.SecondaryAdapter
	c.FallbackSSIDs = append([]string(nil), newCfg.FallbackSSIDs...)
	c.ProbeTargets = append([]string(nil), newCfg.ProbeTargets...)
	c.ProbeIntervalMs = newCfg.ProbeIntervalMs
	c.ProbeTimeoutMs = newCfg.ProbeTimeoutMs
	c.FailoverThreshold = newCfg.FailoverThreshold
	c.RecoveryThreshold = newCfg.RecoveryThreshold
	c.PrimaryActiveMetric = newCfg.PrimaryActiveMetric
	c.PrimaryInactiveMetric = newCfg.PrimaryInactiveMetric
	c.SecondaryActiveMetric = newCfg.SecondaryActiveMetric
	c.SecondaryInactiveMetric = newCfg.SecondaryInactiveMetric
	c.AutoFailover = newCfg.AutoFailover
	c.AutoConnectFallbackWifi = newCfg.AutoConnectFallbackWifi
	c.AutoWifiRoaming = newCfg.AutoWifiRoaming
	c.WifiPrioritySSIDs = append([]string(nil), newCfg.WifiPrioritySSIDs...)
	c.WifiFailoverThreshold = newCfg.WifiFailoverThreshold
	c.WifiRoamCooldownSec = newCfg.WifiRoamCooldownSec
	c.PingMon = newCfg.PingMon.Clone()
	c.FailoverPolicy = newCfg.FailoverPolicy
	c.EnableWindowsToast = newCfg.EnableWindowsToast
	c.ToastCooldownSec = newCfg.ToastCooldownSec
	c.NotifyOnRecovery = newCfg.NotifyOnRecovery

	return nil
}

// Validate checks configuration values for sanity
func (c *Config) Validate() error {
	if c.ListenAddr == "" {
		return errors.New("listen_addr cannot be empty")
	}
	if c.PrimaryAdapter == "" {
		return errors.New("primary_adapter cannot be empty")
	}
	if c.SecondaryAdapter == "" {
		return errors.New("secondary_adapter cannot be empty")
	}
	if len(c.ProbeTargets) == 0 {
		return errors.New("at least one probe_target is required")
	}
	if c.ProbeIntervalMs < 500 {
		return errors.New("probe_interval_ms must be at least 500ms")
	}
	if c.ProbeTimeoutMs < 200 {
		return errors.New("probe_timeout_ms must be at least 200ms")
	}
	if c.FailoverThreshold < 1 {
		return errors.New("failover_threshold must be >= 1")
	}
	if c.RecoveryThreshold < 1 {
		return errors.New("recovery_threshold must be >= 1")
	}
	if c.PrimaryActiveMetric < 1 || c.PrimaryInactiveMetric < 1 ||
		c.SecondaryActiveMetric < 1 || c.SecondaryInactiveMetric < 1 {
		return errors.New("interface metrics must be >= 1")
	}
	if c.WifiFailoverThreshold < 1 {
		c.WifiFailoverThreshold = 3
	}
	if c.WifiRoamCooldownSec < 1 {
		c.WifiRoamCooldownSec = 30
	}
	if c.FailoverPolicy == "" {
		c.FailoverPolicy = "auto"
	} else if c.FailoverPolicy != "auto" && c.FailoverPolicy != "ask_first" {
		return errors.New("failover_policy must be 'auto' or 'ask_first'")
	}
	if c.ToastCooldownSec < 0 {
		c.ToastCooldownSec = 60
	}
	return c.PingMon.Validate()
}

// Load loads config from JSON file; if file does not exist, it saves DefaultConfig() and returns it
func Load(path string) (*Config, error) {
	if path == "" {
		path = DefaultConfigFileName
	}

	data, err := os.ReadFile(path)
	if err != nil {
		if os.IsNotExist(err) {
			cfg := DefaultConfig()
			if saveErr := Save(path, cfg); saveErr != nil {
				return nil, fmt.Errorf("failed to create default config %s: %w", path, saveErr)
			}
			return cfg, nil
		}
		return nil, fmt.Errorf("failed to read config file %s: %w", path, err)
	}

	cfg := DefaultConfig()
	if err := json.Unmarshal(data, cfg); err != nil {
		return nil, fmt.Errorf("failed to parse JSON from %s: %w", path, err)
	}

	if err := cfg.Validate(); err != nil {
		return nil, fmt.Errorf("invalid config in %s: %w", path, err)
	}

	return cfg, nil
}

// Save writes config to a JSON file formatted with indent
func Save(path string, cfg *Config) error {
	if path == "" {
		path = DefaultConfigFileName
	}

	cfg.mu.RLock()
	defer cfg.mu.RUnlock()

	dir := filepath.Dir(path)
	if dir != "" && dir != "." {
		if err := os.MkdirAll(dir, 0755); err != nil {
			return fmt.Errorf("failed to create config dir: %w", err)
		}
	}

	data, err := json.MarshalIndent(cfg, "", "  ")
	if err != nil {
		return fmt.Errorf("failed to serialize config: %w", err)
	}

	if err := os.WriteFile(path, data, 0644); err != nil {
		return fmt.Errorf("failed to write config to %s: %w", path, err)
	}

	return nil
}

// SavePingPreset saves targets as a named preset in PingMon, sets active preset, and validates.
func (c *Config) SavePingPreset(name string, targets []string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	pm := c.PingMon.Clone()
	if err := pm.SavePreset(name, targets); err != nil {
		return err
	}
	if err := pm.Validate(); err != nil {
		return err
	}
	c.PingMon = pm
	return nil
}

// DeletePingPreset removes a preset by name from PingMon and validates.
func (c *Config) DeletePingPreset(name string) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	pm := c.PingMon.Clone()
	if err := pm.DeletePreset(name); err != nil {
		return err
	}
	if err := pm.Validate(); err != nil {
		return err
	}
	c.PingMon = pm
	return nil
}

