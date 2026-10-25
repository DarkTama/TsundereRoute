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
	cfg.ProbeIntervalMs = 100 // too low (< 500)
	if err := cfg.Validate(); err == nil {
		t.Error("expected error on probe interval < 500")
	}

	cfg = DefaultConfig()
	cfg.ProbeTargets = nil
	if err := cfg.Validate(); err == nil {
		t.Error("expected error on empty probe targets")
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

func TestPingMonLoadMissingSectionUsesDefaults(t *testing.T) {
	p := filepath.Join(t.TempDir(), "c.json")
	if err := os.WriteFile(p, []byte(`{"probe_interval_ms": 2500}`), 0644); err != nil {
		t.Fatal(err)
	}
	cfg, err := Load(p)
	if err != nil {
		t.Fatal(err)
	}
	if cfg.PingMon.ActivePreset != "Default" || cfg.ProbeIntervalMs != 2500 {
		t.Errorf("unexpected: %+v", cfg.PingMon)
	}
}
