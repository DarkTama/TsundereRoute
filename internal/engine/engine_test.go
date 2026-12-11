package engine

import (
	"sync"
	"testing"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/i18n"
	"github.com/DarkTama/TsundereRoute/internal/notify"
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
	cfg.WifiPrioritySSIDs = []string{"Hotspot"}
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

func TestEngineAskFirstPolicyAndActions(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.FailoverPolicy = "ask_first"
	cfg.EnableWindowsToast = true
	cfg.ToastCooldownSec = 60
	cfg.RecoveryThreshold = 2

	mockNotifier := notify.NewMockNotifier()
	prober := probe.NewProber(cfg, nil)
	eng := NewEngine(cfg, nil, nil, prober, mockNotifier)

	downStats := map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter: {
			ConfiguredName: cfg.PrimaryAdapter,
			State:          probe.StateDown,
		},
		cfg.SecondaryAdapter: {
			ConfiguredName: cfg.SecondaryAdapter,
			State:          probe.StateHealthy,
		},
	}

	// 1. Primary goes down. Under ask_first policy, active link must NOT switch automatically!
	eng.handleProbeCycle(downStats)

	st := eng.GetStatus()
	if st.ActiveLink != LinkPrimary {
		t.Fatalf("expected ActiveLink to stay Primary in ask_first mode, got %s", st.ActiveLink)
	}
	if st.PendingRecommendation == nil {
		t.Fatalf("expected PendingRecommendation to be set")
	}
	if st.PendingRecommendation.Action != "switch_secondary" {
		t.Errorf("expected recommendation action 'switch_secondary', got %s", st.PendingRecommendation.Action)
	}

	// Verify notification sent with interactive action buttons
	if mockNotifier.Count() != 1 {
		t.Fatalf("expected 1 toast notification, got %d", mockNotifier.Count())
	}
	lastToast := mockNotifier.Last()
	if lastToast.Kind != notify.KindFailoverAsk || lastToast.Action != notify.ActionSwitchToSecondary {
		t.Errorf("expected a switch-to-secondary question, got %+v", lastToast)
	}
	if lastToast.ActionLabel == "" || lastToast.DismissLabel == "" {
		t.Errorf("expected labels for both buttons, got %+v", lastToast)
	}

	// 2. Cooldown check: second cycle with down primary should NOT send another toast
	eng.handleProbeCycle(downStats)
	if mockNotifier.Count() != 1 {
		t.Errorf("expected toast count to remain 1 due to cooldown, got %d", mockNotifier.Count())
	}

	// 3. User clicks Switch Now: ExecuteAction("switch_secondary", "")
	if err := eng.ExecuteAction("switch_secondary", ""); err != nil {
		t.Fatalf("ExecuteAction switch_secondary failed: %v", err)
	}

	st = eng.GetStatus()
	if st.ActiveLink != LinkSecondary {
		t.Errorf("expected ActiveLink to be Secondary after user action, got %s", st.ActiveLink)
	}
	if st.PendingRecommendation != nil {
		t.Errorf("expected PendingRecommendation to be cleared after action, got %+v", st.PendingRecommendation)
	}

	// 4. Primary recovers while on Secondary: ask_first recommends switch_primary
	mockNotifier.Clear()
	cfg.ToastCooldownSec = 0 // allow toast without waiting 60s
	recoveryStats := map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter: {
			ConfiguredName:       cfg.PrimaryAdapter,
			State:                probe.StateHealthy,
			ConsecutiveSuccesses: 2,
		},
		cfg.SecondaryAdapter: {
			ConfiguredName: cfg.SecondaryAdapter,
			State:          probe.StateHealthy,
		},
	}

	eng.handleProbeCycle(recoveryStats)
	st = eng.GetStatus()
	if st.ActiveLink != LinkSecondary {
		t.Fatalf("expected ActiveLink to remain Secondary until confirmed, got %s", st.ActiveLink)
	}
	if st.PendingRecommendation == nil || st.PendingRecommendation.Action != "switch_primary" {
		t.Fatalf("expected switch_primary recommendation, got %+v", st.PendingRecommendation)
	}
	if mockNotifier.Count() != 1 {
		t.Fatalf("expected 1 recovery notification, got %d", mockNotifier.Count())
	}

	// 5. User confirms recovery switch
	if err := eng.ExecuteAction("switch_primary", ""); err != nil {
		t.Fatalf("ExecuteAction switch_primary failed: %v", err)
	}
	st = eng.GetStatus()
	if st.ActiveLink != LinkPrimary {
		t.Errorf("expected ActiveLink to be Primary after confirmation, got %s", st.ActiveLink)
	}
	if st.PendingRecommendation != nil {
		t.Errorf("expected PendingRecommendation to be cleared, got %+v", st.PendingRecommendation)
	}
}

func TestEngineIgnoreAction(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.FailoverPolicy = "ask_first"
	mockNotifier := notify.NewMockNotifier()
	prober := probe.NewProber(cfg, nil)
	eng := NewEngine(cfg, nil, nil, prober, mockNotifier)

	eng.handleProbeCycle(map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter:   {ConfiguredName: cfg.PrimaryAdapter, State: probe.StateDown},
		cfg.SecondaryAdapter: {ConfiguredName: cfg.SecondaryAdapter, State: probe.StateHealthy},
	})

	st := eng.GetStatus()
	if st.PendingRecommendation == nil {
		t.Fatalf("expected pending recommendation")
	}

	// User clicks ignore
	if err := eng.ExecuteAction("ignore", ""); err != nil {
		t.Fatalf("ExecuteAction ignore failed: %v", err)
	}

	st = eng.GetStatus()
	if st.PendingRecommendation != nil {
		t.Errorf("expected pending recommendation to be cleared on ignore, got %+v", st.PendingRecommendation)
	}
	if st.ActiveLink != LinkPrimary {
		t.Errorf("expected ActiveLink to remain Primary, got %s", st.ActiveLink)
	}
}

func TestEngineAskFirstWifiRoaming(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.FailoverPolicy = "ask_first"
	cfg.AutoWifiRoaming = true
	cfg.WifiPrioritySSIDs = []string{"Home_WiFi", "Hotspot_Fallback"}

	var mu sync.Mutex
	connectCalled := false

	wifiMgr := wifi.NewWifiManager()
	wifiMgr.SetFetchers(
		func() ([]string, error) {
			return []string{"Home_WiFi", "Hotspot_Fallback"}, nil
		},
		func(iface string) (string, string, error) {
			return "Home_WiFi", "connected", nil
		},
	)
	wifiMgr.SetConnectHandler(func(profile, ssid, iface string) error {
		mu.Lock()
		connectCalled = true
		mu.Unlock()
		return nil
	})

	mockNotifier := notify.NewMockNotifier()
	prober := probe.NewProber(cfg, nil)
	eng := NewEngine(cfg, nil, wifiMgr, prober, mockNotifier)
	eng.activeLink = LinkSecondary

	// Secondary Wi-Fi fails
	stats := map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter:   {ConfiguredName: cfg.PrimaryAdapter, State: probe.StateDown},
		cfg.SecondaryAdapter: {ConfiguredName: cfg.SecondaryAdapter, State: probe.StateDown, ConsecutiveFailures: 5},
	}

	eng.handleProbeCycle(stats)

	mu.Lock()
	didConnect := connectCalled
	mu.Unlock()

	// In ask_first mode, should NOT connect immediately
	if didConnect {
		t.Errorf("expected ask_first to NOT connect automatically before confirmation")
	}

	st := eng.GetStatus()
	if st.PendingRecommendation == nil || st.PendingRecommendation.Action != "roam_wifi" {
		t.Fatalf("expected roam_wifi recommendation, got %+v", st.PendingRecommendation)
	}

	// User confirms roam_wifi
	if err := eng.ExecuteAction("roam_wifi", st.PendingRecommendation.Target); err != nil {
		t.Fatalf("ExecuteAction roam_wifi failed: %v", err)
	}

	time.Sleep(50 * time.Millisecond)
	mu.Lock()
	didConnectAfter := connectCalled
	mu.Unlock()

	if !didConnectAfter {
		t.Errorf("expected wifi connection after ExecuteAction roam_wifi")
	}
}

func TestEngineAutoRecoveryToastAndI18n(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.FailoverPolicy = "auto"
	cfg.FailoverThreshold = 1
	cfg.RecoveryThreshold = 1
	cfg.EnableWindowsToast = true
	cfg.ToastCooldownSec = 0
	cfg.NotifyOnRecovery = true
	cfg.Language = "id"
	cfg.TsundereQuotes = false

	mockNotifier := notify.NewMockNotifier()
	prober := probe.NewProber(cfg, nil)
	eng := NewEngine(cfg, nil, nil, prober, mockNotifier)

	// Failover to secondary in Indonesian
	eng.handleProbeCycle(map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter:   {ConfiguredName: cfg.PrimaryAdapter, State: probe.StateDown, ConsecutiveFailures: 1},
		cfg.SecondaryAdapter: {ConfiguredName: cfg.SecondaryAdapter, State: probe.StateHealthy, ConsecutiveSuccesses: 1},
	})
	if mockNotifier.Count() != 1 {
		t.Fatalf("expected 1 failover toast, got %d", mockNotifier.Count())
	}
	failToast := mockNotifier.Last()
	if failToast.Title != i18n.T("id", "notify.failover.title", cfg.SecondaryAdapter) {
		t.Errorf("expected Indonesian failover title, got %q", failToast.Title)
	}

	// Recover primary in auto mode: must NOT offer a "switch back to cable" action button
	mockNotifier.Clear()
	eng.handleProbeCycle(map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter:   {ConfiguredName: cfg.PrimaryAdapter, State: probe.StateHealthy, ConsecutiveSuccesses: 1},
		cfg.SecondaryAdapter: {ConfiguredName: cfg.SecondaryAdapter, State: probe.StateHealthy, ConsecutiveSuccesses: 2},
	})
	if mockNotifier.Count() != 1 {
		t.Fatalf("expected 1 recovery toast, got %d", mockNotifier.Count())
	}
	recToast := mockNotifier.Last()
	if recToast.Action != "" {
		t.Fatalf("expected NO action buttons on auto-mode recovery toast, got %+v", recToast)
	}
	if recToast.Title != i18n.T("id", "notify.recovered.title", cfg.PrimaryAdapter) {
		t.Errorf("expected Indonesian recovery title, got %q", recToast.Title)
	}
	if recToast.Body != i18n.T("id", "notify.recovered.body", cfg.PrimaryAdapter) {
		t.Errorf("expected Indonesian recovery body, got %q", recToast.Body)
	}

	// Empty config.Language uses system default via i18n.Resolve
	i18n.SetSystemDefault("en")
	cfg.Language = ""
	eng.activeLink = LinkSecondary
	mockNotifier.Clear()
	eng.handleProbeCycle(map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter:   {ConfiguredName: cfg.PrimaryAdapter, State: probe.StateHealthy, ConsecutiveSuccesses: 1},
		cfg.SecondaryAdapter: {ConfiguredName: cfg.SecondaryAdapter, State: probe.StateHealthy, ConsecutiveSuccesses: 3},
	})
	if mockNotifier.Last().Title != i18n.T("en", "notify.recovered.title", cfg.PrimaryAdapter) {
		t.Errorf("expected English system-default title, got %q", mockNotifier.Last().Title)
	}
}

func TestEngineSummaryActiveSSID(t *testing.T) {
	cfg := config.DefaultConfig()
	wifiMgr := wifi.NewWifiManager()
	wifiMgr.SetFetchers(
		func() ([]string, error) { return []string{"Home_WiFi"}, nil },
		func(iface string) (string, string, error) { return "Home_WiFi", "connected", nil },
	)

	prober := probe.NewProber(cfg, nil)
	eng := NewEngine(cfg, nil, wifiMgr, prober)

	// Cycle on primary: active_ssid must be ""
	eng.handleProbeCycle(map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter:   {ConfiguredName: cfg.PrimaryAdapter, State: probe.StateHealthy, ConsecutiveSuccesses: 2},
		cfg.SecondaryAdapter: {ConfiguredName: cfg.SecondaryAdapter, State: probe.StateHealthy, ConsecutiveSuccesses: 2},
	})
	if got := eng.Summary().ActiveSSID; got != "" {
		t.Fatalf("expected empty ActiveSSID on primary link, got %q", got)
	}

	// Switch to secondary: active_ssid uses cached value
	if err := eng.SetMode(ModeForceSecondary); err != nil {
		t.Fatalf("SetMode: %v", err)
	}
	if got := eng.Summary().ActiveSSID; got != "Home_WiFi" {
		t.Fatalf("expected cached ActiveSSID 'Home_WiFi' on secondary link, got %q", got)
	}
}

func TestEngineReconfigureAppliesNewMode(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.FailoverPolicy = "ask_first"
	prober := probe.NewProber(cfg, nil)
	eng := NewEngine(cfg, nil, nil, prober)
	eng.handleProbeCycle(map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter:   {ConfiguredName: cfg.PrimaryAdapter, State: probe.StateDown},
		cfg.SecondaryAdapter: {ConfiguredName: cfg.SecondaryAdapter, State: probe.StateHealthy},
	})

	other := config.DefaultConfig()
	other.Mode = string(ModeForceSecondary)
	other.PrimaryAdapter = "Ethernet 2"
	cfg.ReplaceFrom(other)
	eng.Reconfigure()

	sum := eng.Summary()
	if sum.Mode != ModeForceSecondary || sum.ActiveLink != LinkSecondary || sum.Pending || sum.PrimaryName != "Ethernet 2" {
		t.Fatalf("unexpected summary after Reconfigure: %+v", sum)
	}
}

func isQuote(lang string, c i18n.Category, s string) bool {
	for i := 0; s != "" && i18n.Quote(lang, c, i) != ""; i++ {
		if i18n.Quote(lang, c, i) == s {
			return true
		}
	}
	return false
}

func TestNotificationQuotes(t *testing.T) {
	for _, enabled := range []bool{true, false} {
		cfg := config.DefaultConfig()
		cfg.Language = "id"
		cfg.ToastCooldownSec = 0
		cfg.RecoveryThreshold = 1
		cfg.TsundereQuotes = enabled
		mock := notify.NewMockNotifier()
		eng := NewEngine(cfg, nil, nil, probe.NewProber(cfg, nil), mock)
		cycle := func(primary probe.ProbeState) {
			eng.handleProbeCycle(map[string]*probe.InterfaceStats{
				cfg.PrimaryAdapter:   {ConfiguredName: cfg.PrimaryAdapter, State: primary, ConsecutiveSuccesses: 3},
				cfg.SecondaryAdapter: {ConfiguredName: cfg.SecondaryAdapter, State: probe.StateHealthy, ConsecutiveSuccesses: 3},
			})
		}

		cycle(probe.StateDown)
		got := mock.Last()
		if enabled != isQuote("id", i18n.QuoteFailover, got.Quote) || (!enabled && got.Quote != "") {
			t.Errorf("enabled=%v: failover quote %q", enabled, got.Quote)
		}
		if got.Title != i18n.T("id", "notify.failover.title", cfg.SecondaryAdapter) {
			t.Errorf("failover title must stay technical, got %q", got.Title)
		}

		cycle(probe.StateHealthy)
		got = mock.Last()
		if enabled != isQuote("id", i18n.QuoteRecovery, got.Quote) || (!enabled && got.Quote != "") {
			t.Errorf("enabled=%v: recovery quote %q", enabled, got.Quote)
		}
		title := i18n.T("id", "notify.recovered.title", cfg.PrimaryAdapter)
		if enabled {
			title = "Ethernet Pulih!"
		}
		if got.Title != title {
			t.Errorf("enabled=%v: recovery title %q", enabled, got.Title)
		}

		cfg.FailoverPolicy = "ask_first"
		cycle(probe.StateDown)
		got = mock.Last()
		title = i18n.T("id", "notify.ask.title", cfg.PrimaryAdapter)
		if enabled {
			title = "Jalur Kabel Ngambek!"
		}
		if got.Kind != notify.KindFailoverAsk || got.Title != title || got.Quote != "" {
			t.Errorf("enabled=%v: ask notification %+v", enabled, got)
		}
	}
}

func TestStateCategory(t *testing.T) {
	sum := func(m Mode, link ActiveLink, p, s probe.ProbeState) Summary {
		return Summary{Mode: m, ActiveLink: link, PrimaryState: p, SecondaryState: s}
	}
	for _, c := range []struct {
		in   Summary
		want i18n.Category
	}{
		{sum(ModeAuto, LinkPrimary, probe.StateHealthy, probe.StateDown), i18n.QuoteHealthy},
		{sum(ModeAuto, LinkPrimary, probe.StateDegraded, probe.StateHealthy), i18n.QuoteDegraded},
		{sum(ModeAuto, LinkSecondary, probe.StateDown, probe.StateHealthy), i18n.QuoteHealthy},
		{sum(ModeForcePrimary, LinkPrimary, probe.StateHealthy, probe.StateHealthy), i18n.QuoteForcePrimary},
		{sum(ModeForceSecondary, LinkSecondary, probe.StateHealthy, probe.StateHealthy), i18n.QuoteForceSecondary},
		{sum(ModeForcePrimary, LinkPrimary, probe.StateDown, probe.StateDisconnected), i18n.QuoteBothDown},
		{sum(ModeAuto, LinkPrimary, probe.StateUnknown, probe.StateUnknown), ""},
	} {
		if got := stateCategory(c.in); got != c.want {
			t.Errorf("stateCategory(%+v) = %q, want %q", c.in, got, c.want)
		}
	}
}

func TestSummaryQuoteStableWithinCategory(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.Language = "en"
	eng := NewEngine(cfg, nil, nil, probe.NewProber(cfg, nil))
	if err := eng.SetMode(ModeForcePrimary); err != nil {
		t.Fatal(err)
	}
	first := eng.Summary().Quote
	if !isQuote("en", i18n.QuoteForcePrimary, first) {
		t.Fatalf("unexpected quote %q", first)
	}
	for i := 0; i < 20; i++ {
		if got := eng.Summary().Quote; got != first {
			t.Fatalf("quote changed within a category: %q -> %q", first, got)
		}
	}
	if err := eng.SetMode(ModeForceSecondary); err != nil {
		t.Fatal(err)
	}
	if got := eng.Summary().Quote; !isQuote("en", i18n.QuoteForceSecondary, got) {
		t.Fatalf("unexpected quote %q", got)
	}

	cfg.TsundereQuotes = false
	if got := eng.Summary().Quote; got != "" {
		t.Fatalf("expected no quote when disabled, got %q", got)
	}
}

func TestDashboardAutoModeQuote(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.Language = "en"
	eng := NewEngine(cfg, nil, nil, probe.NewProber(cfg, nil))
	if err := eng.SetMode(ModeForcePrimary); err != nil {
		t.Fatal(err)
	}
	if err := eng.SetMode(ModeAuto); err != nil {
		t.Fatal(err)
	}
	// Without probe data the state is unknown, so feed categories directly.
	first := eng.dashboardQuote(cfg, i18n.QuoteHealthy)
	if !isQuote("en", i18n.QuoteAutoMode, first) {
		t.Fatalf("expected an auto-mode line, got %q", first)
	}
	if got := eng.dashboardQuote(cfg, i18n.QuoteHealthy); got != first {
		t.Fatalf("auto-mode line changed within a state: %q", got)
	}
	if got := eng.dashboardQuote(cfg, i18n.QuoteDegraded); !isQuote("en", i18n.QuoteDegraded, got) {
		t.Fatalf("expected a degraded line, got %q", got)
	}
	if got := eng.dashboardQuote(cfg, i18n.QuoteHealthy); !isQuote("en", i18n.QuoteHealthy, got) {
		t.Fatalf("expected a healthy line, got %q", got)
	}
}

func TestEngineOutageHistoryTracking(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.FailoverPolicy = "auto"
	cfg.FailoverThreshold = 1
	cfg.RecoveryThreshold = 1

	prober := probe.NewProber(cfg, nil)
	eng := NewEngine(cfg, nil, nil, prober)

	eng.handleProbeCycle(map[string]*probe.InterfaceStats{
		cfg.PrimaryAdapter:   {ConfiguredName: cfg.PrimaryAdapter, State: probe.StateDown, ConsecutiveFailures: 1},
		cfg.SecondaryAdapter: {ConfiguredName: cfg.SecondaryAdapter, State: probe.StateHealthy, ConsecutiveSuccesses: 1},
	})

	days, pName, sName := eng.HistorySnapshot(1)
	if pName != cfg.PrimaryAdapter || sName != cfg.SecondaryAdapter {
		t.Fatalf("unexpected link names: %q, %q", pName, sName)
	}
	if len(days) != 1 || len(days[0].Links) != 2 {
		t.Fatalf("unexpected history snapshot: %+v", days)
	}
	if days[0].Links[0].Failovers != 1 || days[0].Links[0].RTOCount != 1 {
		t.Fatalf("expected 1 failover and 1 RTO on primary, got %+v", days[0].Links[0])
	}

	// Empty primary adapter (Wi-Fi-only mode) must be skipped without crashing.
	cfg2 := config.DefaultConfig()
	cfg2.PrimaryAdapter = ""
	eng2 := NewEngine(cfg2, nil, nil, probe.NewProber(cfg2, nil))
	eng2.handleProbeCycle(map[string]*probe.InterfaceStats{
		cfg2.SecondaryAdapter: {ConfiguredName: cfg2.SecondaryAdapter, State: probe.StateDown, ConsecutiveFailures: 1},
	})
	days2, pName2, sName2 := eng2.HistorySnapshot(1)
	if pName2 != "" || sName2 != cfg2.SecondaryAdapter {
		t.Fatalf("unexpected link names for wifi-only: %q, %q", pName2, sName2)
	}
	if len(days2) != 1 || len(days2[0].Links) != 1 || days2[0].Links[0].RTOCount != 1 {
		t.Fatalf("expected 1 link with 1 RTO for wifi-only, got %+v", days2)
	}
}
