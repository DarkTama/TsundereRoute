package engine

import (
	"testing"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/probe"
)

func TestEngineModeSwitching(t *testing.T) {
	cfg := config.DefaultConfig()
	prober := probe.NewProber(cfg, nil)
	eng := NewEngine(cfg, nil, nil, prober)

	// Initial mode should be Auto
	st := eng.GetStatus()
	if st.Mode != ModeAuto {
		t.Errorf("expected mode auto, got %s", st.Mode)
	}

	// Switch to ForcePrimary
	if err := eng.SetMode(ModeForcePrimary); err != nil {
		t.Fatalf("SetMode ForcePrimary failed: %v", err)
	}
	st = eng.GetStatus()
	if st.Mode != ModeForcePrimary {
		t.Errorf("expected mode force_primary, got %s", st.Mode)
	}
	if st.ActiveLink != LinkPrimary {
		t.Errorf("expected active link primary, got %s", st.ActiveLink)
	}

	// Switch to ForceSecondary
	if err := eng.SetMode(ModeForceSecondary); err != nil {
		t.Fatalf("SetMode ForceSecondary failed: %v", err)
	}
	st = eng.GetStatus()
	if st.Mode != ModeForceSecondary {
		t.Errorf("expected mode force_secondary, got %s", st.Mode)
	}
	if st.ActiveLink != LinkSecondary {
		t.Errorf("expected active link secondary, got %s", st.ActiveLink)
	}

	// Switch back to Auto
	if err := eng.SetMode(ModeAuto); err != nil {
		t.Fatalf("SetMode Auto failed: %v", err)
	}
	st = eng.GetStatus()
	if st.Mode != ModeAuto {
		t.Errorf("expected mode auto, got %s", st.Mode)
	}
}

func TestEngineFailoverCycle(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.FailoverThreshold = 2
	cfg.RecoveryThreshold = 2

	prober := probe.NewProber(cfg, nil)
	eng := NewEngine(cfg, nil, nil, prober)

	// Mock stats where primary is down
	stats := map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter: {
			ConfiguredName:      cfg.PrimaryAdapter,
			State:               probe.StateDown,
			ConsecutiveFailures: 3,
		},
		cfg.SecondaryAdapter: {
			ConfiguredName:       cfg.SecondaryAdapter,
			State:                probe.StateHealthy,
			ConsecutiveSuccesses: 3,
		},
	}

	eng.handleProbeCycle(stats)

	st := eng.GetStatus()
	if st.ActiveLink != LinkSecondary {
		t.Errorf("expected active link secondary after primary went down, got %s", st.ActiveLink)
	}

	// Now mock primary recovering
	stats[cfg.PrimaryAdapter].State = probe.StateHealthy
	stats[cfg.PrimaryAdapter].ConsecutiveSuccesses = 3
	stats[cfg.PrimaryAdapter].ConsecutiveFailures = 0

	eng.handleProbeCycle(stats)

	st = eng.GetStatus()
	if st.ActiveLink != LinkPrimary {
		t.Errorf("expected active link primary after recovery, got %s", st.ActiveLink)
	}
}
