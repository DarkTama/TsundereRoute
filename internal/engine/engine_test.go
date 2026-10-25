package engine

import (
	"sync"
	"testing"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/probe"
	"github.com/DarkTama/TsundereRoute/internal/wifi"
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

func TestWifiRoamingTrigger(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.AutoWifiRoaming = true
	cfg.WifiPrioritySSIDs = []string{"Office_WiFi", "Home_WiFi", "My_Phone_Hotspot"}
	cfg.WifiFailoverThreshold = 2
	cfg.WifiRoamCooldownSec = 30

	wifiMgr := wifi.NewWifiManager()
	var connectedTarget string
	var mu sync.Mutex

	wifiMgr.SetFetchers(
		func() ([]string, error) {
			return []string{"Office_WiFi", "Home_WiFi", "My_Phone_Hotspot"}, nil
		},
		func(iface string) (string, string, error) {
			mu.Lock()
			defer mu.Unlock()
			if connectedTarget != "" {
				return connectedTarget, "connected", nil
			}
			return "Office_WiFi", "connected", nil
		},
	)
	wifiMgr.SetConnectHandler(func(profile, ssid, iface string) error {
		mu.Lock()
		defer mu.Unlock()
		connectedTarget = profile
		return nil
	})

	prober := probe.NewProber(cfg, nil)
	eng := NewEngine(cfg, nil, wifiMgr, prober)

	// Simulate primary (Ethernet) down, and secondary (Wi-Fi) DOWN with consecutive failures
	stats := map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter: {
			ConfiguredName:      cfg.PrimaryAdapter,
			State:               probe.StateDown,
			ConsecutiveFailures: 3,
		},
		cfg.SecondaryAdapter: {
			ConfiguredName:      cfg.SecondaryAdapter,
			State:               probe.StateDown,
			ConsecutiveFailures: 3,
			PacketLoss:          90.0,
		},
	}

	eng.handleProbeCycle(stats)

	// Wait briefly for background goroutine connect
	time.Sleep(50 * time.Millisecond)

	mu.Lock()
	gotTarget := connectedTarget
	mu.Unlock()

	if gotTarget != "Home_WiFi" {
		t.Errorf("expected roaming to hop to next priority SSID 'Home_WiFi', got '%s'", gotTarget)
	}

	st := eng.GetStatus()
	if !st.WifiRoamingActive {
		t.Errorf("expected WifiRoamingActive to be true")
	}
	expectedQuote := "Ugh! This Wi-Fi is acting up! I'm hopping over to your mobile hotspot, don't complain!"
	if st.TsundereQuote != expectedQuote {
		t.Errorf("expected tsundere quote %q, got %q", expectedQuote, st.TsundereQuote)
	}
}

func TestWifiRoamingCooldown(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.AutoWifiRoaming = true
	cfg.WifiPrioritySSIDs = []string{"Office_WiFi", "Home_WiFi", "Hotspot"}
	cfg.WifiRoamCooldownSec = 30

	wifiMgr := wifi.NewWifiManager()
	connectCount := 0
	var mu sync.Mutex

	wifiMgr.SetFetchers(
		func() ([]string, error) {
			return []string{"Office_WiFi", "Home_WiFi", "Hotspot"}, nil
		},
		func(iface string) (string, string, error) {
			return "Office_WiFi", "connected", nil
		},
	)
	wifiMgr.SetConnectHandler(func(profile, ssid, iface string) error {
		mu.Lock()
		defer mu.Unlock()
		connectCount++
		return nil
	})

	prober := probe.NewProber(cfg, nil)
	eng := NewEngine(cfg, nil, wifiMgr, prober)

	stats := map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter: {
			ConfiguredName: cfg.PrimaryAdapter,
			State:          probe.StateDown,
		},
		cfg.SecondaryAdapter: {
			ConfiguredName:      cfg.SecondaryAdapter,
			State:               probe.StateDown,
			ConsecutiveFailures: 5,
		},
	}

	// First cycle triggers roam
	eng.handleProbeCycle(stats)
	time.Sleep(50 * time.Millisecond)

	// Second cycle within cooldown should NOT trigger another roam
	eng.handleProbeCycle(stats)
	time.Sleep(50 * time.Millisecond)

	mu.Lock()
	count := connectCount
	mu.Unlock()

	if count != 1 {
		t.Errorf("expected exactly 1 connect call due to cooldown, got %d", count)
	}
}

func TestWifiFailbackOnPrimaryRecovery(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.AutoWifiRoaming = true
	cfg.WifiPrioritySSIDs = []string{"Office_WiFi", "Home_WiFi"}
	cfg.WifiRoamCooldownSec = 0
	cfg.RecoveryThreshold = 2

	wifiMgr := wifi.NewWifiManager()
	var connectedTarget string
	var mu sync.Mutex

	wifiMgr.SetFetchers(
		func() ([]string, error) {
			return []string{"Office_WiFi", "Home_WiFi"}, nil
		},
		func(iface string) (string, string, error) {
			mu.Lock()
			defer mu.Unlock()
			if connectedTarget != "" {
				return connectedTarget, "connected", nil
			}
			return "Home_WiFi", "connected", nil // Currently on fallback
		},
	)
	wifiMgr.SetConnectHandler(func(profile, ssid, iface string) error {
		mu.Lock()
		defer mu.Unlock()
		connectedTarget = profile
		return nil
	})

	prober := probe.NewProber(cfg, nil)
	eng := NewEngine(cfg, nil, wifiMgr, prober)
	eng.roamingActive = true
	eng.activeLink = LinkSecondary

	// Primary recovers!
	stats := map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter: {
			ConfiguredName:       cfg.PrimaryAdapter,
			State:                probe.StateHealthy,
			ConsecutiveSuccesses: 3,
		},
		cfg.SecondaryAdapter: {
			ConfiguredName:       cfg.SecondaryAdapter,
			State:                probe.StateHealthy,
			ConsecutiveSuccesses: 5,
		},
	}

	eng.handleProbeCycle(stats)
	time.Sleep(50 * time.Millisecond)

	st := eng.GetStatus()
	if st.ActiveLink != LinkPrimary {
		t.Errorf("expected active link to recover to primary, got %s", st.ActiveLink)
	}

	mu.Lock()
	gotTarget := connectedTarget
	mu.Unlock()

	if gotTarget != "Office_WiFi" {
		t.Errorf("expected Wi-Fi to failback to preferred SSID 'Office_WiFi', got '%s'", gotTarget)
	}
}
