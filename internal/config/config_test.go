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
