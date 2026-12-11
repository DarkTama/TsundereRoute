package engine

import (
	"errors"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/notify"
	"github.com/DarkTama/TsundereRoute/internal/probe"
	"github.com/DarkTama/TsundereRoute/internal/routing"
	"github.com/DarkTama/TsundereRoute/internal/wifi"
)

type noLinkOps struct{ probe.ProbeOps }

func (noLinkOps) GetAdapterDetail(string) (*routing.AdapterDetail, error) {
	return nil, errors.New("no link")
}

func TestEngineWifiOnly(t *testing.T) {
	old := isElevated
	isElevated = func() bool { return true }
	t.Cleanup(func() { isElevated = old })

	// The hook only sees adapters that exist, so use a real name; it changes nothing.
	adapters, err := routing.GetAdaptersAddressesNative()
	if err != nil || len(adapters) == 0 {
		t.Skip("no adapters")
	}
	var applied atomic.Int32
	metrics := &routing.MetricManager{}
	metrics.SetMetricHook(func(string, int) error { applied.Add(1); return nil })

	cfg := config.DefaultConfig()
	cfg.PrimaryAdapter = ""
	cfg.SecondaryAdapter = adapters[0].Name
	cfg.Mode = string(ModeForcePrimary) // left over from before
	cfg.ToastCooldownSec = 0
	prober := probe.NewProber(cfg, nil)
	prober.SetProbeOps(noLinkOps{})
	toasts := notify.NewMockNotifier()
	eng := NewEngine(cfg, metrics, nil, prober, toasts)

	eng.Start()
	defer eng.Stop()
	eng.Reconfigure()
	for _, s := range []probe.ProbeState{probe.StateDown, probe.StateHealthy, probe.StateDisconnected} {
		eng.handleProbeCycle(map[string]*probe.InterfaceStats{
			cfg.SecondaryAdapter: {ConfiguredName: cfg.SecondaryAdapter, State: s, ConsecutiveSuccesses: 5},
		})
	}
	for _, m := range []Mode{ModeForcePrimary, ModeForceSecondary} {
		if err := eng.SetMode(m); !errors.Is(err, ErrNoPrimary) {
			t.Errorf("SetMode(%s) = %v, want ErrNoPrimary", m, err)
		}
	}
	for _, a := range []string{"switch_primary", "switch_secondary"} {
		if err := eng.ExecuteAction(a, ""); !errors.Is(err, ErrNoPrimary) {
			t.Errorf("ExecuteAction(%s) = %v, want ErrNoPrimary", a, err)
		}
	}

	if n := applied.Load(); n != 0 {
		t.Errorf("metrics applied %d times", n)
	}
	if got := toasts.Last(); got != nil {
		t.Errorf("unexpected toast %+v", got)
	}
	st := eng.GetStatus()
	for _, ev := range st.RecentEvents {
		if strings.Contains(ev.Title, "Failover") || strings.Contains(ev.Title, "Failback") || ev.Level == "error" {
			t.Errorf("unexpected event %+v", ev)
		}
	}
	sum := eng.Summary()
	if !sum.WifiOnly || sum.Mode != ModeAuto || sum.ActiveLink != LinkSecondary || sum.PrimaryName != "" || sum.PrimaryState != "" || st.Primary != nil {
		t.Errorf("unexpected status: %+v primary=%+v", sum, st.Primary)
	}
	if cfg.GetMode() != string(ModeForcePrimary) {
		t.Errorf("rejected switches must not be persisted, mode %q", cfg.GetMode())
	}

	// Control: the same hook does see metric changes once a primary exists.
	cfg.PrimaryAdapter = adapters[0].Name
	if err := eng.SetMode(ModeForceSecondary); err != nil || applied.Load() == 0 {
		t.Errorf("control: err=%v applied=%d", err, applied.Load())
	}
}

func TestEngineWifiOnlyStillRoams(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.PrimaryAdapter = ""
	cfg.WifiPrioritySSIDs = []string{"Office", "Hotspot"}
	connected := make(chan string, 1)
	wifiMgr := wifi.NewWifiManager()
	wifiMgr.SetFetchers(
		func() ([]string, error) { return cfg.WifiPrioritySSIDs, nil },
		func(string) (string, string, error) { return "Office", "connected", nil },
	)
	wifiMgr.SetNetworkScanner(func(string) ([]wifi.VisibleNetwork, error) {
		return []wifi.VisibleNetwork{
			{SSID: "Office", SignalPercent: 75, HasProfile: true, Connected: true},
			{SSID: "Hotspot", SignalPercent: 70, HasProfile: true},
		}, nil
	})
	wifiMgr.SetConnectHandler(func(profile, _, _ string) error { connected <- profile; return nil })
	eng := NewEngine(cfg, nil, wifiMgr, probe.NewProber(cfg, nil))

	eng.handleProbeCycle(map[string]*probe.InterfaceStats{
		cfg.SecondaryAdapter: {State: probe.StateDown, ConsecutiveFailures: 5},
	})

	select {
	case got := <-connected:
		if got != "Hotspot" {
			t.Errorf("roamed to %q, want Hotspot", got)
		}
	case <-time.After(2 * time.Second):
		t.Fatal("no Wi-Fi roaming without a primary adapter")
	}
}
