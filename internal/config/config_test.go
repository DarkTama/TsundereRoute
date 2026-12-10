package config

import (
	"os"
	"path/filepath"
	"testing"
)

func TestDefaultConfig(t *testing.T) {
	cfg := DefaultConfig()
	if cfg.ListenAddr != "127.0.0.1:9099" {
		t.Errorf("expected 127.0.0.1:9099, got %s", cfg.ListenAddr)
	}
	if cfg.PrimaryAdapter != "Ethernet" {
		t.Errorf("expected Ethernet, got %s", cfg.PrimaryAdapter)
	}
	if cfg.SecondaryAdapter != "Wi-Fi" {
		t.Errorf("expected Wi-Fi, got %s", cfg.SecondaryAdapter)
	}
	if !cfg.AutoWifiRoaming {
		t.Errorf("expected AutoWifiRoaming to be true by default")
	}
	if cfg.WifiPrioritySSIDs == nil {
		t.Errorf("expected default WifiPrioritySSIDs to be an empty list, not nil")
	}
	if cfg.WifiFailoverThreshold != 3 {
		t.Errorf("expected default WifiFailoverThreshold to be 3, got %d", cfg.WifiFailoverThreshold)
	}
	if cfg.WifiRoamCooldownSec != 30 {
		t.Errorf("expected default WifiRoamCooldownSec to be 30, got %d", cfg.WifiRoamCooldownSec)
	}
	if cfg.FailoverPolicy != "auto" {
		t.Errorf("expected default FailoverPolicy to be 'auto', got %s", cfg.FailoverPolicy)
	}
	if !cfg.EnableWindowsToast {
		t.Errorf("expected default EnableWindowsToast to be true")
	}
	if cfg.ToastCooldownSec != 60 {
		t.Errorf("expected default ToastCooldownSec to be 60, got %d", cfg.ToastCooldownSec)
	}
	if !cfg.NotifyOnRecovery {
		t.Errorf("expected default NotifyOnRecovery to be true")
	}
	if err := cfg.Validate(); err != nil {
		t.Fatalf("default config failed validation: %v", err)
	}
}

func TestLoadSaveConfig(t *testing.T) {
	tmpDir := t.TempDir()
	cfgPath := filepath.Join(tmpDir, "test_config.json")

	// 1. Should create default when file does not exist
	cfg, err := Load(cfgPath)
	if err != nil {
		t.Fatalf("Load should succeed on nonexistent file by creating default: %v", err)
	}
	if cfg.PrimaryActiveMetric != 10 {
		t.Errorf("expected primary metric 10, got %d", cfg.PrimaryActiveMetric)
	}

	// 2. Modify and save
	cfg.PrimaryActiveMetric = 12
	cfg.ProbeIntervalMs = 3000
	if err := Save(cfgPath, cfg); err != nil {
		t.Fatalf("Save failed: %v", err)
	}

	// 3. Reload and verify
	reloaded, err := Load(cfgPath)
	if err != nil {
		t.Fatalf("Reload failed: %v", err)
	}
	if reloaded.PrimaryActiveMetric != 12 {
		t.Errorf("expected updated metric 12, got %d", reloaded.PrimaryActiveMetric)
	}
	if reloaded.ProbeIntervalMs != 3000 {
		t.Errorf("expected updated interval 3000, got %d", reloaded.ProbeIntervalMs)
	}

	_ = os.Remove(cfgPath)
}

func TestConfigValidation(t *testing.T) {
	cfg := DefaultConfig()

	cfg.ListenAddr = ""
	if err := cfg.Validate(); err == nil {
		t.Error("expected error on empty ListenAddr")
	}

	cfg = DefaultConfig()
	cfg.ListenAddr = "0.0.0.0:9099"
	if err := cfg.Validate(); err == nil {
		t.Error("expected error on non-loopback ListenAddr")
	}

	for _, addr := range []string{"127.0.0.1:9099", "localhost:9099", "[::1]:9099"} {
		cfg = DefaultConfig()
		cfg.ListenAddr = addr
		if err := cfg.Validate(); err != nil {
			t.Errorf("expected loopback ListenAddr %q to be valid, got: %v", addr, err)
		}
	}

	cfg = DefaultConfig()
	cfg.ProbeIntervalMs = 100 // too low (< 500)
	if err := cfg.Validate(); err == nil {
		t.Error("expected error on probe interval < 500")
	}

	cfg = DefaultConfig()
	cfg.FailoverPolicy = "invalid_policy"
	if err := cfg.Validate(); err == nil {
		t.Error("expected error on invalid FailoverPolicy")
	}
}

func TestPingMonDefaultsAndValidation(t *testing.T) {
	cfg := DefaultConfig()
	pm := cfg.PingMon
	if pm.IntervalMs != 1000 || pm.TimeoutMs != 1000 || pm.LogMode != LogFailures || !pm.Autostart {
		t.Errorf("unexpected defaults: %+v", pm)
	}
	if got := pm.ActiveTargets(); len(got) != 5 || got[0] != GatewayKeyword {
		t.Errorf("unexpected default targets: %v", got)
	}

	bad := []func(p *PingMonConfig){
		func(p *PingMonConfig) { p.IntervalMs = 99 },
		func(p *PingMonConfig) { p.LogMode = "bogus" },
		func(p *PingMonConfig) { p.ActivePreset = "nope" },
		func(p *PingMonConfig) { p.Presets[0].Targets = append(p.Presets[0].Targets, "bad host") },
		func(p *PingMonConfig) { p.Presets[0].Targets = append(p.Presets[0].Targets, "1.1.1.1") },
		func(p *PingMonConfig) { p.Presets = append(p.Presets, PingPreset{Name: "Default"}) },
		func(p *PingMonConfig) { p.LogRetentionDays = 0 },
	}
	for i, mut := range bad {
		c := DefaultConfig()
		mut(&c.PingMon)
		if err := c.Validate(); err == nil {
			t.Errorf("case %d: expected validation error", i)
		}
	}
}

func TestPingMonBackwardCompatAndClone(t *testing.T) {
	cfg := DefaultConfig()
	cfg.PingMon.IntervalMs = 250

	// A legacy payload without a pingmon section must not wipe it.
	legacy := cfg.Clone()
	legacy.PingMon = PingMonConfig{}
	legacy.ProbeIntervalMs = 3000
	if err := cfg.UpdateFrom(legacy); err != nil {
		t.Fatalf("legacy update failed: %v", err)
	}
	if cfg.PingMon.IntervalMs != 250 || cfg.ProbeIntervalMs != 3000 {
		t.Errorf("pingmon not preserved: %+v", cfg.PingMon)
	}

	cl := cfg.Clone()
	cl.PingMon.Presets[0].Targets[0] = "changed"
	if cfg.PingMon.Presets[0].Targets[0] == "changed" {
		t.Error("Clone shares preset slices")
	}
}

func TestPingMonPresetSaveDelete(t *testing.T) {
	cfg := DefaultConfig()

	// Cannot delete Default
	if err := cfg.DeletePingPreset("Default"); err == nil {
		t.Fatal("expected error deleting Default preset")
	}

	// Save new preset
	if err := cfg.SavePingPreset("Helldivers 2", []string{"1.1.1.1", "8.8.8.8"}); err != nil {
		t.Fatalf("failed to save preset: %v", err)
	}

	pm := cfg.PingMonSnapshot()
	if pm.ActivePreset != "Helldivers 2" {
		t.Fatalf("expected ActivePreset Helldivers 2, got %s", pm.ActivePreset)
	}
	if len(pm.ActiveTargets()) != 2 {
		t.Fatalf("expected 2 active targets, got %d", len(pm.ActiveTargets()))
	}

	// Update existing preset
	if err := cfg.SavePingPreset("Helldivers 2", []string{"9.9.9.9"}); err != nil {
		t.Fatalf("failed to update preset: %v", err)
	}
	pm = cfg.PingMonSnapshot()
	if len(pm.ActiveTargets()) != 1 || pm.ActiveTargets()[0] != "9.9.9.9" {
		t.Fatalf("expected updated target 9.9.9.9, got %v", pm.ActiveTargets())
	}

	// Delete preset
	if err := cfg.DeletePingPreset("Helldivers 2"); err != nil {
		t.Fatalf("failed to delete preset: %v", err)
	}
	pm = cfg.PingMonSnapshot()
	if pm.ActivePreset != "Default" {
		t.Fatalf("expected fallback to Default active preset, got %s", pm.ActivePreset)
	}
	if len(pm.Presets) != 1 {
		t.Fatalf("expected 1 preset remaining, got %d", len(pm.Presets))
	}
}

