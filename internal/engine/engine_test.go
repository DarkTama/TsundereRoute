package engine

import (
	"testing"
	"time"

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

	// Mock stats where primary is down and secondary is healthy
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
		t.Errorf("expected active link secondary after primary went down and secondary healthy, got %s", st.ActiveLink)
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

func TestEngineNoFailoverToDeadSecondary(t *testing.T) {
	cfg := config.DefaultConfig()
	prober := probe.NewProber(cfg, nil)
	eng := NewEngine(cfg, nil, nil, prober)

	// Case 1: Primary is DOWN, but Secondary is DISCONNECTED
	stats := map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter: {
			ConfiguredName:      cfg.PrimaryAdapter,
			State:               probe.StateDown,
			ConsecutiveFailures: 3,
		},
		cfg.SecondaryAdapter: {
			ConfiguredName: cfg.SecondaryAdapter,
			State:          probe.StateDisconnected,
		},
	}

	eng.handleProbeCycle(stats)

	st := eng.GetStatus()
	if st.ActiveLink != LinkPrimary {
		t.Errorf("expected active link to remain primary when secondary is disconnected, got %s", st.ActiveLink)
	}

	// Case 2: Primary is DOWN, Secondary is DOWN
	stats[cfg.SecondaryAdapter].State = probe.StateDown
	eng.handleProbeCycle(stats)

	st = eng.GetStatus()
	if st.ActiveLink != LinkPrimary {
		t.Errorf("expected active link to remain primary when secondary is down, got %s", st.ActiveLink)
	}

	// Case 3: Secondary becomes HEALTHY -> Now failover should activate!
	stats[cfg.SecondaryAdapter].State = probe.StateHealthy
	stats[cfg.SecondaryAdapter].ConsecutiveSuccesses = 2
	eng.handleProbeCycle(stats)

	st = eng.GetStatus()
	if st.ActiveLink != LinkSecondary {
		t.Errorf("expected active link to switch to secondary once secondary becomes healthy, got %s", st.ActiveLink)
	}
}

func TestEngineTriggerWifiRateLimit(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.FallbackSSIDs = []string{"Hotspot"}
	prober := probe.NewProber(cfg, nil)
	eng := NewEngine(cfg, nil, nil, prober)

	// Artificially set lastWifiTrigger to 5 seconds ago
	eng.lastWifiTrigger = time.Now().Add(-5 * time.Second)

	// Calling TriggerFallbackWifi should be rate-limited (< 30s)
	eng.TriggerFallbackWifi()

	// lastWifiTrigger should NOT have been updated
	if time.Since(eng.lastWifiTrigger) < 4*time.Second {
		t.Errorf("TriggerFallbackWifi was executed despite rate limit")
	}
}
