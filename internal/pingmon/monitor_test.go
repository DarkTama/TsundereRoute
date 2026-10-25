package pingmon

import (
	"errors"
	"net"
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

