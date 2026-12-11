package pingmon

import (
	"errors"
	"net"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/icmp"
)

func TestMonitorBlockedVsTimeoutClassification(t *testing.T) {
	fakeNow := time.Date(2026, 10, 25, 10, 0, 0, 0, time.UTC)
	var pingCount atomic.Int32

	pinger := icmp.PingerFunc(func(src, dst net.IP, ttl int, timeout time.Duration) icmp.Result {
		n := pingCount.Add(1)
		switch n {
		case 1:
			return icmp.Result{Status: icmp.StatusOK, RTT: 12.5}
		case 2:
			return icmp.Result{Status: icmp.StatusTimeout}
		case 3:
			return icmp.Result{Status: icmp.StatusBlocked, Code: 10013}
		case 4:
			// Error that IsBlocked classifies as blocked
			return icmp.Result{Status: icmp.StatusError, Err: errors.New("wsaeacces simulated")}
		default:
			return icmp.Result{Status: icmp.StatusOK, RTT: 10.0}
		}
	})

	cfg := config.PingMonConfig{
		Autostart:      false,
		IntervalMs:     100,
		TimeoutMs:      100,
		Source:         "auto",
		RetentionMin:   10,
		StatsWindowSec: 60,
		LogMode:        config.LogOff,
		ActivePreset:   "test",
		Presets: []config.PingPreset{
			{Name: "test", Targets: []string{"1.2.3.4"}},
		},
	}

	d := Deps{
		Pinger: pinger,
		IsBlocked: func(err error) bool {
			return err != nil && err.Error() == "wsaeacces simulated"
		},
		Now: func() time.Time { return fakeNow },
	}

	m := New(d)
	m.Apply(cfg)
	m.Start()

	// Wait for pings
	for pingCount.Load() < 4 {
		time.Sleep(10 * time.Millisecond)
	}
	m.Stop()

	hist, ok := m.History("1.2.3.4", 0)
	if !ok {
		t.Fatalf("expected target in history")
	}
	if len(hist) < 4 {
		t.Fatalf("expected at least 4 samples, got %d", len(hist))
	}

	// Sample 1: OK (code 0)
	if hist[0][1] != 12.5 || hist[0][2] != float64(StatusOK) {
		t.Errorf("sample 1 mismatch: %+v", hist[0])
	}
	// Sample 2: Timeout (code 1)
	if hist[1][1] != -1 || hist[1][2] != float64(StatusTimeout) {
		t.Errorf("sample 2 mismatch: %+v", hist[1])
	}
	// Sample 3: Blocked (code 2)
	if hist[2][1] != -1 || hist[2][2] != float64(StatusBlocked) {
		t.Errorf("sample 3 mismatch: %+v", hist[2])
	}
	// Sample 4: Blocked via IsBlocked (code 2)
	// Note: in monitor.go, IsBlocked check applies when src != nil, but in auto mode src is nil.
	// Let's verify sample 4: when src is nil, StatusError stays StatusError
	if hist[3][2] != float64(StatusError) {
		t.Errorf("sample 4 mismatch (expected StatusError with nil src): %+v", hist[3])
	}
}

func TestMonitorGatewayResolution(t *testing.T) {
	var gwCalled atomic.Bool
	gwIP := net.ParseIP("192.168.1.1").To4()

	d := Deps{
		Pinger: icmp.PingerFunc(func(src, dst net.IP, ttl int, timeout time.Duration) icmp.Result {
			if !dst.Equal(gwIP) {
				t.Errorf("expected echo to gateway IP %v, got %v", gwIP, dst)
			}
			return icmp.Result{Status: icmp.StatusOK, RTT: 2.5}
		}),
		Gateway: func() (net.IP, error) {
			gwCalled.Store(true)
			return gwIP, nil
		},
		Now: time.Now,
	}

	cfg := config.PingMonConfig{
		Autostart:      false,
		IntervalMs:     100,
		TimeoutMs:      100,
		Source:         "auto",
		RetentionMin:   10,
		StatsWindowSec: 60,
		LogMode:        config.LogOff,
		ActivePreset:   "gw-test",
		Presets: []config.PingPreset{
			{Name: "gw-test", Targets: []string{config.GatewayKeyword}},
		},
	}

	m := New(d)
	m.Apply(cfg)
	m.Start()

	time.Sleep(150 * time.Millisecond)
	m.Stop()

	if !gwCalled.Load() {
		t.Fatalf("expected Gateway lookup to be called")
	}

	st := m.Status()
	if len(st.Targets) != 1 {
		t.Fatalf("expected 1 target, got %d", len(st.Targets))
	}
	tgt := st.Targets[0]
	if tgt.IP != "192.168.1.1" {
		t.Fatalf("expected resolved target IP 192.168.1.1, got %s", tgt.IP)
	}
	if tgt.Display != "gateway [192.168.1.1]" {
		t.Fatalf("unexpected display: %s", tgt.Display)
	}
}

func TestMonitorDeltaAndExportRows(t *testing.T) {
	d := Deps{
		Pinger: icmp.PingerFunc(func(src, dst net.IP, ttl int, timeout time.Duration) icmp.Result {
			return icmp.Result{Status: icmp.StatusOK, RTT: 5.0}
		}),
		Now: time.Now,
	}

	cfg := config.PingMonConfig{
		Autostart:      false,
		IntervalMs:     100,
		TimeoutMs:      100,
		Source:         "auto",
		RetentionMin:   10,
		StatsWindowSec: 60,
		LogMode:        config.LogOff,
		ActivePreset:   "test",
		Presets: []config.PingPreset{
			{Name: "test", Targets: []string{"1.1.1.1"}},
		},
	}

	m := New(d)
	m.Apply(cfg)
	m.Start()

	time.Sleep(250 * time.Millisecond)
	m.Stop()

	// ExportRows
	rows := m.ExportRows()
	if len(rows) == 0 {
		t.Fatalf("expected ExportRows to have samples")
	}
	// Check row content: [timestamp, target, ip, source, status, rtt]
	r0 := rows[0]
	if r0[1] != "1.1.1.1" || r0[2] != "1.1.1.1" || r0[4] != "ok" {
		t.Fatalf("unexpected export row: %v", r0)
	}

	// Delta
	cursors := make(map[string]int64)
	// First delta call initializes cursor to newest sample
	delta1 := m.Delta(cursors)
	if len(delta1) != 0 {
		t.Fatalf("first Delta should initialize cursors and return empty map")
	}
	// Push a new sample manually by using History since cursor
	// Delta with cursor at 0 should return history since 0
	cursors["1.1.1.1"] = 0
	delta2 := m.Delta(cursors)
	if len(delta2["1.1.1.1"]) != len(rows) {
		t.Fatalf("expected %d samples in delta2, got %d", len(rows), len(delta2["1.1.1.1"]))
	}
}

func TestMonitorRateWarning(t *testing.T) {
	d := Deps{
		Pinger: icmp.PingerFunc(func(src, dst net.IP, ttl int, timeout time.Duration) icmp.Result {
			return icmp.Result{Status: icmp.StatusOK, RTT: 5.0}
		}),
		Now: time.Now,
	}

	cfg := config.PingMonConfig{
		IntervalMs:   200, // < 500ms
		ActivePreset: "test",
		Presets:      []config.PingPreset{{Name: "test", Targets: []string{"8.8.8.8"}}},
	}
	m := New(d)
	m.Apply(cfg)
	st := m.Status()
	if st.RateWarning == "" {
		t.Errorf("expected RateWarning when interval is 200ms")
	}

	cfg.IntervalMs = 1000
	m.Apply(cfg)
	st = m.Status()
	if st.RateWarning != "" {
		t.Errorf("expected no RateWarning when interval is 1000ms")
	}
}

func TestMonitorSaveDeletePreset(t *testing.T) {
	d := Deps{
		Pinger: icmp.PingerFunc(func(src, dst net.IP, ttl int, timeout time.Duration) icmp.Result {
			return icmp.Result{Status: icmp.StatusOK, RTT: 5.0}
		}),
		Now: time.Now,
	}

	m := New(d)
	cfg := config.DefaultPingMon()
	cfg.ActivePreset = "Default"
	cfg.Presets = []config.PingPreset{{Name: "Default", Targets: []string{"1.1.1.1", "8.8.8.8"}}}
	m.Apply(cfg)

	// Save preset with currently monitored targets
	newCfg, err := m.SavePreset("Gaming")
	if err != nil {
		t.Fatalf("SavePreset failed: %v", err)
	}
	if newCfg.ActivePreset != "Gaming" {
		t.Fatalf("expected ActivePreset Gaming, got %s", newCfg.ActivePreset)
	}
	if len(newCfg.Presets) != 2 {
		t.Fatalf("expected 2 presets, got %d", len(newCfg.Presets))
	}

	// Delete Default should fail
	if _, err := m.DeletePreset("Default"); err == nil {
		t.Fatal("expected error deleting Default preset")
	}

	// Delete Gaming preset
	delCfg, err := m.DeletePreset("Gaming")
	if err != nil {
		t.Fatalf("DeletePreset failed: %v", err)
	}
	if delCfg.ActivePreset != "Default" {
		t.Fatalf("expected active preset reset to Default, got %s", delCfg.ActivePreset)
	}
	if len(delCfg.Presets) != 1 {
		t.Fatalf("expected 1 preset, got %d", len(delCfg.Presets))
	}
}

func TestMonitorWifiSignalSamplingCadence(t *testing.T) {
	type step struct {
		offset    time.Duration
		wantCalls int
		wantPct   uint8
		wantOK    bool
	}
	base := time.Date(2026, 12, 11, 10, 0, 0, 0, time.UTC)

	tests := []struct {
		name     string
		interval time.Duration
		steps    []step
	}{
		{
			name:     "sub-second interval enforces 1s floor across targets",
			interval: 200 * time.Millisecond,
			steps: []step{
				{0 * time.Millisecond, 1, 90, true},
				{5 * time.Millisecond, 1, 90, true}, // second target same tick
				{200 * time.Millisecond, 1, 90, true},
				{500 * time.Millisecond, 1, 90, true},
				{999 * time.Millisecond, 1, 90, true},
				{1000 * time.Millisecond, 2, 85, true},
				{1005 * time.Millisecond, 2, 85, true}, // second target same tick
				{1400 * time.Millisecond, 2, 85, true},
				{2000 * time.Millisecond, 3, 80, true},
			},
		},
		{
			name:     "2s interval samples once per 2s interval",
			interval: 2 * time.Second,
			steps: []step{
				{0 * time.Millisecond, 1, 90, true},
				{10 * time.Millisecond, 1, 90, true},
				{1000 * time.Millisecond, 1, 90, true},
				{1999 * time.Millisecond, 1, 90, true},
				{2000 * time.Millisecond, 2, 85, true},
				{2005 * time.Millisecond, 2, 85, true},
				{4000 * time.Millisecond, 3, 80, true},
			},
		},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			readings := []int{90, 85, 80, 75}
			calls := 0
			m := New(Deps{
				WifiSignal: func() (int, bool, error) {
					v := readings[calls]
					calls++
					return v, true, nil
				},
			})

			for i, s := range tc.steps {
				pct, ok := m.sampleWifiSignal(base.Add(s.offset), tc.interval)
				if calls != s.wantCalls || pct != s.wantPct || ok != s.wantOK {
					t.Fatalf("step %d (+%v): got calls=%d pct=%d ok=%v, want calls=%d pct=%d ok=%v",
						i, s.offset, calls, pct, ok, s.wantCalls, s.wantPct, s.wantOK)
				}
			}
		})
	}
}

func TestMonitorWifiSignalInHistoryDeltaStatusAndCSV(t *testing.T) {
	var connected atomic.Bool
	var signalPct atomic.Int32
	var readerCalls atomic.Int32
	connected.Store(true)
	signalPct.Store(76)

	var pingCalls atomic.Int32
	base := time.Date(2026, 12, 11, 10, 0, 0, 0, time.UTC)

	d := Deps{
		Pinger: icmp.PingerFunc(func(src, dst net.IP, ttl int, timeout time.Duration) icmp.Result {
			pingCalls.Add(1)
			return icmp.Result{Status: icmp.StatusOK, RTT: 14.5}
		}),
		WifiSignal: func() (int, bool, error) {
			readerCalls.Add(1)
			if !connected.Load() {
				return 0, false, nil
			}
			return int(signalPct.Load()), true, nil
		},
		Now: func() time.Time {
			// Advance by 1s per ping call would create equal timestamps across 2 targets only if grouped,
			// so keep a monotonic microsecond bump per call while staying < 1s for the initial burst.
			return base.Add(time.Duration(pingCalls.Load()) * 10 * time.Millisecond)
		},
	}

	m := New(d)
	m.Apply(config.PingMonConfig{
		IntervalMs:     100,
		TimeoutMs:      100,
		Source:         "auto",
		RetentionMin:   10,
		StatsWindowSec: 60,
		LogMode:        config.LogOff,
		ActivePreset:   "test",
		Presets:        []config.PingPreset{{Name: "test", Targets: []string{"1.1.1.1", "8.8.8.8"}}},
	})
	m.Start()
	for pingCalls.Load() < 4 {
		time.Sleep(10 * time.Millisecond)
	}
	st := m.Status()
	m.Stop()

	if st.WifiSignalPercent == nil || *st.WifiSignalPercent != 76 {
		t.Fatalf("expected Status.WifiSignalPercent = 76, got %v", st.WifiSignalPercent)
	}
	// Sub-second fake clock stays within 1s, so reader should only be invoked once across both targets.
	if got := readerCalls.Load(); got != 1 {
		t.Fatalf("expected WifiSignal reader called once within 1s window, got %d", got)
	}

	hist, ok := m.History("1.1.1.1", 0)
	if !ok || len(hist) == 0 {
		t.Fatalf("expected history for 1.1.1.1")
	}
	if len(hist[0]) != 4 || hist[0][3] != 76 {
		t.Fatalf("expected 4-element history tuple with signal 76, got %v", hist[0])
	}

	cursors := map[string]int64{"1.1.1.1": 0}
	delta := m.Delta(cursors)
	if len(delta["1.1.1.1"]) == 0 || len(delta["1.1.1.1"][0]) != 4 || delta["1.1.1.1"][0][3] != 76 {
		t.Fatalf("expected 4-element delta tuple with signal 76, got %v", delta["1.1.1.1"])
	}

	rows := m.ExportRows()
	if len(rows) == 0 || len(rows[0]) != 8 || rows[0][6] != "76" || rows[0][7] != "" {
		t.Fatalf("expected export row with signal '76' and empty vpn, got %v", rows)
	}

	// Now test when Wi-Fi is disconnected: Status field omitted, tuples length 3, CSV column empty.
	connected.Store(false)
	pingCalls.Store(0)
	m.Start()
	for pingCalls.Load() < 2 {
		time.Sleep(10 * time.Millisecond)
	}
	stOff := m.Status()
	m.Stop()

	if stOff.WifiSignalPercent != nil {
		t.Fatalf("expected nil WifiSignalPercent when disconnected, got %v", *stOff.WifiSignalPercent)
	}
	histOff, _ := m.History("1.1.1.1", 0)
	if len(histOff) == 0 || len(histOff[0]) != 3 {
		t.Fatalf("expected 3-element history tuple without Wi-Fi, got %v", histOff)
	}
	rowsOff := m.ExportRows()
	if len(rowsOff) == 0 || len(rowsOff[0]) != 8 || rowsOff[0][6] != "" || rowsOff[0][7] != "" {
		t.Fatalf("expected empty wifi_signal_percent and vpn CSV columns when disconnected, got %v", rowsOff)
	}
}

func TestMonitorVPNHistoryTransitionsAndDelta(t *testing.T) {
	now := time.Date(2026, 12, 11, 10, 0, 0, 0, time.UTC)
	var mu sync.Mutex
	curNow := now
	curVPN := ""
	var pingCalls atomic.Int32

	d := Deps{
		Pinger: icmp.PingerFunc(func(src, dst net.IP, ttl int, timeout time.Duration) icmp.Result {
			pingCalls.Add(1)
			return icmp.Result{Status: icmp.StatusOK, RTT: 10.0}
		}),
		VPN: func() string {
			mu.Lock()
			defer mu.Unlock()
			return curVPN
		},
		Now: func() time.Time {
			mu.Lock()
			defer mu.Unlock()
			return curNow
		},
	}

	m := New(d)
	m.Apply(config.PingMonConfig{
		IntervalMs:     100,
		TimeoutMs:      100,
		Source:         "auto",
		RetentionMin:   10,
		StatsWindowSec: 60,
		LogMode:        config.LogOff,
		ActivePreset:   "test",
		Presets:        []config.PingPreset{{Name: "test", Targets: []string{"1.1.1.1"}}},
	})

	// Seed deterministic samples directly across two runs? Let's test HistoryWithVPN and DeltaTracker
	// cleanly via samples stored in ring + live Monitor sampling.
	m.Start()
	for pingCalls.Load() < 1 {
		time.Sleep(10 * time.Millisecond)
	}
	tracker := m.NewDeltaTracker()

	// Unchanged VPN ("") -> DeltaTracker returns empty changes on next sample.
	mu.Lock()
	curNow = curNow.Add(2 * time.Second)
	mu.Unlock()
	before := pingCalls.Load()
	for pingCalls.Load() == before {
		time.Sleep(10 * time.Millisecond)
	}
	_, changesSame := tracker.Next()
	if len(changesSame) != 0 {
		m.Stop()
		t.Fatalf("expected no vpn_changes when VPN remained empty, got %+v", changesSame)
	}

	// Switch to CloudflareWARP -> DeltaTracker emits one change.
	mu.Lock()
	curVPN = "CloudflareWARP"
	curNow = curNow.Add(2 * time.Second)
	mu.Unlock()
	before = pingCalls.Load()
	for pingCalls.Load() == before {
		time.Sleep(10 * time.Millisecond)
	}
	_, changesOn := tracker.Next()
	if len(changesOn) != 1 || changesOn[0].VPN != "CloudflareWARP" {
		m.Stop()
		t.Fatalf("expected 1 transition to CloudflareWARP, got %+v", changesOn)
	}

	// Subsequent sample while still CloudflareWARP -> omitted.
	mu.Lock()
	curNow = curNow.Add(2 * time.Second)
	mu.Unlock()
	before = pingCalls.Load()
	for pingCalls.Load() == before {
		time.Sleep(10 * time.Millisecond)
	}
	_, changesSteady := tracker.Next()
	if len(changesSteady) != 0 {
		m.Stop()
		t.Fatalf("expected no vpn_changes when VPN remained CloudflareWARP, got %+v", changesSteady)
	}

	// Disconnect VPN ("") -> DeltaTracker emits "" transition.
	mu.Lock()
	curVPN = ""
	curNow = curNow.Add(2 * time.Second)
	mu.Unlock()
	before = pingCalls.Load()
	for pingCalls.Load() == before {
		time.Sleep(10 * time.Millisecond)
	}
	_, changesOff := tracker.Next()
	m.Stop()
	if len(changesOff) != 1 || changesOff[0].VPN != "" {
		t.Fatalf("expected 1 transition to empty VPN, got %+v", changesOff)
	}

	hd, ok := m.HistoryWithVPN("1.1.1.1", 0)
	if !ok || len(hd.Samples) < 4 {
		t.Fatalf("expected HistoryWithVPN samples >= 4, got ok=%v len=%d", ok, len(hd.Samples))
	}
	if len(hd.VPNChanges) < 3 {
		t.Fatalf("expected initial state + on + off in vpn_changes, got %+v", hd.VPNChanges)
	}
	if hd.VPNChanges[0].VPN != "" || hd.VPNChanges[1].VPN != "CloudflareWARP" || hd.VPNChanges[len(hd.VPNChanges)-1].VPN != "" {
		t.Fatalf("unexpected window vpn_changes sequence: %+v", hd.VPNChanges)
	}

	rows := m.ExportRows()
	foundWARP := false
	for _, r := range rows {
		if len(r) == 8 && r[7] == "CloudflareWARP" {
			foundWARP = true
			break
		}
	}
	if !foundWARP {
		t.Fatalf("expected ExportRows to include CloudflareWARP in trailing column, got %v", rows)
	}
}

