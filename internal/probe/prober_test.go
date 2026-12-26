package probe

import (
	"context"
	"errors"
	"fmt"
	"net"
	"os"
	"strings"
	"sync/atomic"
	"syscall"
	"testing"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/routing"
	"golang.org/x/sys/windows"
)

func TestStatsRecomputeMetrics(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.FailoverThreshold = 3
	cfg.RecoveryThreshold = 2

	stat := &InterfaceStats{
		ConfiguredName: "Ethernet",
		State:          StateUnknown,
		History:        make([]Sample, 0, 10),
	}

	// Record 3 successful samples with 10ms, 20ms, 30ms latency
	now := time.Now()
	stat.recordSample(Sample{Timestamp: now, LatencyMs: 10, Success: true}, 10)
	stat.recordSample(Sample{Timestamp: now, LatencyMs: 20, Success: true}, 10)
	stat.recordSample(Sample{Timestamp: now, LatencyMs: 30, Success: true}, 10)
	stat.ConsecutiveSuccesses = 3
	stat.ConsecutiveFailures = 0

	stat.recomputeMetrics(cfg)

	if stat.PacketLoss != 0.0 {
		t.Errorf("expected 0%% loss, got %f", stat.PacketLoss)
	}
	if stat.AvgLatencyMs != 20.0 {
		t.Errorf("expected avg latency 20ms, got %f", stat.AvgLatencyMs)
	}
	if stat.MinLatencyMs != 10.0 {
		t.Errorf("expected min latency 10ms, got %f", stat.MinLatencyMs)
	}
	if stat.MaxLatencyMs != 30.0 {
		t.Errorf("expected max latency 30ms, got %f", stat.MaxLatencyMs)
	}
	if stat.State != StateHealthy {
		t.Errorf("expected state Healthy, got %s", stat.State)
	}

	// Now record failures exceeding failover threshold
	stat.recordSample(Sample{Timestamp: now, LatencyMs: 0, Success: false}, 10)
	stat.recordSample(Sample{Timestamp: now, LatencyMs: 0, Success: false}, 10)
	stat.recordSample(Sample{Timestamp: now, LatencyMs: 0, Success: false}, 10)
	stat.ConsecutiveFailures = 3
	stat.ConsecutiveSuccesses = 0

	stat.recomputeMetrics(cfg)

	if stat.State != StateDown {
		t.Errorf("expected state Down after 3 failures, got %s", stat.State)
	}
	if stat.PacketLoss != 50.0 {
		t.Errorf("expected 50%% loss (3/6), got %f", stat.PacketLoss)
	}
}

func TestIsWSAEACCES(t *testing.T) {
	cases := []struct {
		name     string
		err      error
		expected bool
	}{
		{"nil error", nil, false},
		{"windows.WSAEACCES", windows.WSAEACCES, true},
		{"syscall.Errno(10013)", syscall.Errno(10013), true},
		{
			"wrapped OpError",
			&net.OpError{
				Op:  "dial",
				Net: "tcp",
				Err: &os.SyscallError{
					Syscall: "connectex",
					Err:     syscall.Errno(10013),
				},
			},
			true,
		},
		{
			"string match 10013",
			errors.New("dial tcp 1.1.1.1:53: connectex: An attempt was made to access a socket in a way forbidden by its access permissions. (code 10013)"),
			true,
		},
		{
			"string match access permissions",
			errors.New("connect: forbidden by its access permissions"),
			true,
		},
		{
			"timeout error",
			errors.New("i/o timeout"),
			false,
		},
		{
			"connection refused",
			errors.New("connection refused"),
			false,
		},
	}

	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			got := IsWSAEACCES(tc.err)
			if got != tc.expected {
				t.Errorf("expected IsWSAEACCES(%v) = %v, got %v", tc.err, tc.expected, got)
			}
		})
	}
}

func TestIsWSAENETUNREACH(t *testing.T) {
	cases := []struct {
		name     string
		err      error
		expected bool
	}{
		{"nil error", nil, false},
		{"windows.WSAENETUNREACH", windows.WSAENETUNREACH, true},
		{"syscall.Errno(10051)", syscall.Errno(10051), true},
		{
			"wrapped OpError",
			&net.OpError{
				Op:  "dial",
				Net: "tcp",
				Err: &os.SyscallError{
					Syscall: "connectex",
					Err:     syscall.Errno(10051),
				},
			},
			true,
		},
		{
			"string match 10051",
			errors.New("dial tcp 1.1.1.1:53: connectex: A socket operation was attempted to an unreachable network. (10051)"),
			true,
		},
		{
			"string match unreachable network",
			errors.New("connectex: A socket operation was attempted to an unreachable network."),
			true,
		},
		{
			"10013 error does not match",
			windows.WSAEACCES,
			false,
		},
		{
			"timeout error",
			errors.New("i/o timeout"),
			false,
		},
	}

	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			got := IsWSAENETUNREACH(tc.err)
			if got != tc.expected {
				t.Errorf("expected IsWSAENETUNREACH(%v) = %v, got %v", tc.err, tc.expected, got)
			}
		})
	}
}

// MockProbeOps implements ProbeOps for unit testing
type MockProbeOps struct {
	AdapterDetail *routing.AdapterDetail
	AdapterErr    error
	PingLatency   float64
	PingErr       error
	NCSIResult    bool
	NCSIByIfIndex map[uint32]bool
	NCSIErr       error
	VPNName       string
	VPNIfIndex    uint32
	BestIfName    string
	BestIfIndex   uint32
	BestIfErr     error
	DialLatency   float64
	DialErr       error
	DialFunc      func(target string) (float64, error)
}

func (m *MockProbeOps) GetAdapterDetail(name string) (*routing.AdapterDetail, error) {
	return m.AdapterDetail, m.AdapterErr
}

func (m *MockProbeOps) PingGateway(srcIP, gwIP net.IP, timeout time.Duration) (float64, error) {
	return m.PingLatency, m.PingErr
}

func (m *MockProbeOps) CheckNCSI(ifIndex uint32) (bool, error) {
	if m.NCSIByIfIndex != nil {
		return m.NCSIByIfIndex[ifIndex], m.NCSIErr
	}
	return m.NCSIResult, m.NCSIErr
}

func (m *MockProbeOps) DetectVPN() (string, uint32) {
	return m.VPNName, m.VPNIfIndex
}

func (m *MockProbeOps) BestInterfaceAdapter(dstIP net.IP) (string, uint32, error) {
	return m.BestIfName, m.BestIfIndex, m.BestIfErr
}

func (m *MockProbeOps) DialTarget(ctx context.Context, localIP net.IP, target string, timeout time.Duration) (float64, error) {
	if m.DialFunc != nil {
		return m.DialFunc(target)
	}
	return m.DialLatency, m.DialErr
}

func TestLayeredHealthCheck_VPNBlocked_NCSIOnline(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.FailoverThreshold = 3

	prober := NewProber(cfg, nil)
	mock := &MockProbeOps{
		AdapterDetail: &routing.AdapterDetail{
			Name:        "Ethernet",
			IfIndex:     10,
			OperStatus:  1,
			IPv4:        net.ParseIP("192.168.1.50"),
			GatewayIPv4: net.ParseIP("192.168.1.1"),
			Metric:      10,
		},
		PingLatency: 1.5,
		DialErr:     windows.WSAEACCES, // Blocked by Cloudflare WARP WFP filter
		NCSIResult:  true,              // Windows NCSI confirms internet
		VPNName:     "CloudflareWARP",
	}
	prober.SetProbeOps(mock)

	// Run probe cycle
	prober.ProbeAll()

	st := prober.GetStats(cfg.PrimaryAdapter)
	if st == nil {
		t.Fatalf("expected stats for primary adapter")
	}

	if st.State != StateHealthy {
		t.Errorf("expected state HEALTHY with VPN fallback, got %s", st.State)
	}
	if st.ProbeMode != "vpn_fallback" {
		t.Errorf("expected probe_mode vpn_fallback, got %s", st.ProbeMode)
	}
	if st.VPNDetected != "CloudflareWARP" {
		t.Errorf("expected vpn_detected CloudflareWARP, got %s", st.VPNDetected)
	}
	if st.ConsecutiveFailures != 0 {
		t.Errorf("expected 0 consecutive failures (WSAEACCES must not count as failure), got %d", st.ConsecutiveFailures)
	}
	expectedNote := "Internet probe blocked by VPN tunnel (CloudflareWARP); using gateway + Windows NCSI"
	if st.LastError != expectedNote {
		t.Errorf("expected note %q, got %q", expectedNote, st.LastError)
	}
}

func TestLayeredHealthCheck_GatewayDown(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.FailoverThreshold = 3

	prober := NewProber(cfg, nil)
	mock := &MockProbeOps{
		AdapterDetail: &routing.AdapterDetail{
			Name:        "Ethernet",
			IfIndex:     10,
			OperStatus:  1,
			IPv4:        net.ParseIP("192.168.1.50"),
			GatewayIPv4: net.ParseIP("192.168.1.1"),
			Metric:      10,
		},
		PingErr: fmt.Errorf("request timed out"), // Gateway unreachable
	}
	prober.SetProbeOps(mock)

	// Start with healthy history so threshold transition is exercised cleanly.
	mock.PingErr = nil
	mock.PingLatency = 1.0
	mock.DialLatency = 5.0
	prober.ProbeAll()

	mock.PingErr = fmt.Errorf("request timed out")
	prober.ProbeAll()

	st := prober.GetStats(cfg.PrimaryAdapter)
	if st == nil {
		t.Fatalf("expected stats for primary adapter")
	}
	if st.State == StateDown {
		t.Fatalf("single gateway failure after healthy history should not force DOWN immediately")
	}
	if st.ConsecutiveFailures != 1 {
		t.Fatalf("expected ConsecutiveFailures=1 after single gateway failure, got %d", st.ConsecutiveFailures)
	}
	if !strings.Contains(st.LastError, "Default gateway (192.168.1.1) unreachable") {
		t.Errorf("unexpected LastError: %q", st.LastError)
	}

	prober.ProbeAll()
	if st = prober.GetStats(cfg.PrimaryAdapter); st.State == StateDown {
		t.Fatalf("2 consecutive gateway failures below threshold 3 should not be DOWN, got %s", st.State)
	}

	prober.ProbeAll()
	st = prober.GetStats(cfg.PrimaryAdapter)
	if st.State != StateDown {
		t.Errorf("expected state DOWN after %d consecutive gateway failures, got %s", cfg.FailoverThreshold, st.State)
	}
	if st.ConsecutiveFailures != cfg.FailoverThreshold {
		t.Errorf("expected ConsecutiveFailures=%d, got %d", cfg.FailoverThreshold, st.ConsecutiveFailures)
	}
}

func TestIsWSAEHOSTUNREACH(t *testing.T) {
	tests := []struct {
		name string
		err  error
		want bool
	}{
		{name: "windows errno", err: windows.WSAEHOSTUNREACH, want: true},
		{name: "wrapped errno", err: fmt.Errorf("connectex: %w", &net.OpError{Op: "dial", Err: &os.SyscallError{Syscall: "connectex", Err: windows.WSAEHOSTUNREACH}}), want: true},
		{name: "syscall errno numeric", err: syscall.Errno(10065), want: true},
		{name: "unreachable host string", err: errors.New("connectex: No route to unreachable host"), want: true},
		{name: "code string", err: errors.New("socket error 10065"), want: true},
		{name: "timeout", err: errors.New("i/o timeout"), want: false},
		{name: "nil", err: nil, want: false},
	}
	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			if got := IsWSAEHOSTUNREACH(tc.err); got != tc.want {
				t.Fatalf("IsWSAEHOSTUNREACH(%v) = %v, want %v", tc.err, got, tc.want)
			}
		})
	}
}

func TestProbeTargets_ErrorPreference(t *testing.T) {
	tests := []struct {
		name      string
		delays    map[string]time.Duration
		errs      map[string]error
		latencies map[string]float64
		wantOK    bool
		wantVPN   bool
	}{
		{
			name:   "timeout before 10065 prefers VPN error",
			delays: map[string]time.Duration{"1.1.1.1:443": 0, "9.9.9.9:53": 20 * time.Millisecond},
			errs: map[string]error{
				"1.1.1.1:443": errors.New("i/o timeout"),
				"9.9.9.9:53":  windows.WSAEHOSTUNREACH,
			},
			wantVPN: true,
		},
		{
			name:   "10065 before timeout still returns VPN error",
			delays: map[string]time.Duration{"1.1.1.1:443": 20 * time.Millisecond, "9.9.9.9:53": 0},
			errs: map[string]error{
				"1.1.1.1:443": errors.New("i/o timeout"),
				"9.9.9.9:53":  windows.WSAEHOSTUNREACH,
			},
			wantVPN: true,
		},
		{
			name:   "mixed timeout 10065 10051 returns VPN error regardless of order",
			delays: map[string]time.Duration{"1.1.1.1:443": 0, "8.8.8.8:443": 10 * time.Millisecond, "9.9.9.9:53": 25 * time.Millisecond},
			errs: map[string]error{
				"1.1.1.1:443": errors.New("i/o timeout"),
				"8.8.8.8:443": windows.WSAEHOSTUNREACH,
				"9.9.9.9:53":  windows.WSAENETUNREACH,
			},
			wantVPN: true,
		},
		{
			name:   "one target succeeds despite 10065 on others returns success",
			delays: map[string]time.Duration{"1.1.1.1:443": 20 * time.Millisecond, "9.9.9.9:53": 0},
			errs: map[string]error{
				"1.1.1.1:443": nil,
				"9.9.9.9:53":  windows.WSAEHOSTUNREACH,
			},
			latencies: map[string]float64{"1.1.1.1:443": 12.5},
			wantOK:    true,
		},
		{
			name: "only non-VPN timeouts returns non-VPN error",
			errs: map[string]error{
				"1.1.1.1:443": errors.New("i/o timeout"),
				"9.9.9.9:53":  errors.New("dial timeout"),
			},
			wantVPN: false,
		},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			cfg := config.DefaultConfig()
			targets := make([]string, 0, len(tc.errs))
			for tgt := range tc.errs {
				targets = append(targets, tgt)
			}
			prober := NewProber(cfg, nil)
			mock := &MockProbeOps{
				DialFunc: func(target string) (float64, error) {
					if d := tc.delays[target]; d > 0 {
						time.Sleep(d)
					}
					return tc.latencies[target], tc.errs[target]
				},
			}
			prober.SetProbeOps(mock)

			lat, err := prober.probeTargets(net.ParseIP("192.168.1.50"), targets, time.Second)
			if tc.wantOK {
				if err != nil {
					t.Fatalf("expected success, got err=%v", err)
				}
				if lat != 12.5 {
					t.Fatalf("latency = %v, want 12.5", lat)
				}
				return
			}
			if err == nil {
				t.Fatalf("expected error, got nil")
			}
			if gotVPN := IsVPNBlockedError(err); gotVPN != tc.wantVPN {
				t.Fatalf("IsVPNBlockedError(%v) = %v, want %v", err, gotVPN, tc.wantVPN)
			}
		})
	}
}

func TestLayeredHealthCheck_10065_And_BestInterfaceSelection(t *testing.T) {
	t.Run("10065 + gateway OK + VPN NCSI Internet -> HEALTHY vpn_fallback", func(t *testing.T) {
		cfg := config.DefaultConfig()
		cfg.FailoverThreshold = 3
		prober := NewProber(cfg, nil)
		mock := &MockProbeOps{
			AdapterDetail: &routing.AdapterDetail{
				Name:        "Wi-Fi",
				IfIndex:     12,
				OperStatus:  1,
				IPv4:        net.ParseIP("192.168.1.50"),
				GatewayIPv4: net.ParseIP("192.168.1.1"),
			},
			PingLatency:   2.1,
			DialErr:       windows.WSAEHOSTUNREACH,
			BestIfName:    "CloudflareWARP",
			BestIfIndex:   44,
			VPNName:       "Tailscale",
			VPNIfIndex:    99,
			NCSIByIfIndex: map[uint32]bool{12: false, 44: true, 99: true},
		}
		prober.SetProbeOps(mock)

		prober.ProbeAll()

		st := prober.GetStats(cfg.PrimaryAdapter)
		if st == nil {
			t.Fatalf("expected primary stats")
		}
		if st.State != StateHealthy {
			t.Errorf("State = %s, want %s", st.State, StateHealthy)
		}
		if st.ProbeMode != "vpn_fallback" {
			t.Errorf("ProbeMode = %q, want %q", st.ProbeMode, "vpn_fallback")
		}
		if st.VPNDetected != "CloudflareWARP" {
			t.Errorf("VPNDetected = %q, want %q (best interface should override Tailscale fallback)", st.VPNDetected, "CloudflareWARP")
		}
	})

	t.Run("detectVPNFromBestInterface prefers up best interface over Tailscale fallback", func(t *testing.T) {
		adapters := []routing.AdapterDetail{
			{Name: "Wi-Fi", IfIndex: 12, OperStatus: 1, IsVirtualOrTunnel: false},
			{Name: "Tailscale", IfIndex: 99, OperStatus: 1, IsVirtualOrTunnel: true, Description: "Tailscale Tunnel"},
			{Name: "WAN Miniport (IKEv2)", IfIndex: 44, OperStatus: 1, IsVirtualOrTunnel: true, Description: "WAN Miniport (IKEv2)"},
		}
		checkAlwaysOK := func(uint32) (bool, error) { return true, nil }

		name, idx := detectVPNFromBestInterface(44, nil, 12, adapters, checkAlwaysOK)
		if name != "WAN Miniport (IKEv2)" || idx != 44 {
			t.Fatalf("got (%q, %d), want (%q, %d)", name, idx, "WAN Miniport (IKEv2)", 44)
		}

		// When BestInterface returns physical adapter itself, fall back to detectVPNFromAdapters.
		name, idx = detectVPNFromBestInterface(12, nil, 12, adapters, checkAlwaysOK)
		if name != "Tailscale" || idx != 99 {
			t.Fatalf("fallback on physical ifIndex got (%q, %d), want (%q, %d)", name, idx, "Tailscale", 99)
		}

		// When BestInterface fails, fall back to detectVPNFromAdapters.
		name, idx = detectVPNFromBestInterface(0, errors.New("failed"), 12, adapters, checkAlwaysOK)
		if name != "Tailscale" || idx != 99 {
			t.Fatalf("fallback on error got (%q, %d), want (%q, %d)", name, idx, "Tailscale", 99)
		}
	})
}

func TestLayeredHealthCheck_NormalInternetDown(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.FailoverThreshold = 3

	prober := NewProber(cfg, nil)
	mock := &MockProbeOps{
		AdapterDetail: &routing.AdapterDetail{
			Name:        "Ethernet",
			IfIndex:     10,
			OperStatus:  1,
			IPv4:        net.ParseIP("192.168.1.50"),
			GatewayIPv4: net.ParseIP("192.168.1.1"),
			Metric:      10,
		},
		PingLatency: 2.0,
		DialErr:     errors.New("i/o timeout"), // Real internet failure
	}
	prober.SetProbeOps(mock)

	// Probe up to failover threshold
	for i := 0; i < 3; i++ {
		prober.ProbeAll()
	}

	st := prober.GetStats(cfg.PrimaryAdapter)
	if st == nil {
		t.Fatalf("expected stats for primary adapter")
	}

	if st.State != StateDown {
		t.Errorf("expected state DOWN after 3 internet failures, got %s", st.State)
	}
	if st.ProbeMode != "direct" {
		t.Errorf("expected probe_mode direct, got %s", st.ProbeMode)
	}
	if st.ConsecutiveFailures != 3 {
		t.Errorf("expected 3 consecutive failures, got %d", st.ConsecutiveFailures)
	}
}

func TestLayeredHealthCheck_LinkDisconnected(t *testing.T) {
	cfg := config.DefaultConfig()

	prober := NewProber(cfg, nil)
	mock := &MockProbeOps{
		AdapterDetail: nil, // Adapter missing or unplugged
		AdapterErr:    fmt.Errorf("adapter not found"),
	}
	prober.SetProbeOps(mock)

	prober.ProbeAll()

	st := prober.GetStats(cfg.PrimaryAdapter)
	if st == nil {
		t.Fatalf("expected stats for primary adapter")
	}

	if st.State != StateDisconnected {
		t.Errorf("expected state DISCONNECTED when link down, got %s", st.State)
	}
}

func TestLayeredHealthCheck_VPNFallbackTable(t *testing.T) {
	tests := []struct {
		name             string
		dialErr          error
		vpnName          string
		vpnIfIndex       uint32
		ncsiByIfIndex    map[uint32]bool
		wantState        ProbeState
		wantProbeMode    string
		wantVPNDetected  string
		wantFailures     int
		wantLatencyMs    float64
	}{
		{
			name:          "10051 + gateway OK + VPN adapter NCSI Internet -> Healthy vpn_fallback",
			dialErr:       windows.WSAENETUNREACH,
			vpnName:       "vpn kantor",
			vpnIfIndex:    55,
			ncsiByIfIndex: map[uint32]bool{11: false, 55: true},
			wantState:     StateHealthy,
			wantProbeMode: "vpn_fallback",
			wantVPNDetected: "vpn kantor",
			wantFailures:  0,
			wantLatencyMs: 4.0,
		},
		{
			name:            "10051 + gateway OK + no VPN detected -> direct failure",
			dialErr:         windows.WSAENETUNREACH,
			vpnName:         "",
			vpnIfIndex:      0,
			ncsiByIfIndex:   map[uint32]bool{11: false},
			wantState:       StateDown,
			wantProbeMode:   "direct",
			wantVPNDetected: "",
			wantFailures:    1,
			wantLatencyMs:   0,
		},
		{
			name:            "10013 existing WARP behavior unchanged",
			dialErr:         windows.WSAEACCES,
			vpnName:         "",
			vpnIfIndex:      0,
			ncsiByIfIndex:   map[uint32]bool{10: true},
			wantState:       StateHealthy,
			wantProbeMode:   "vpn_fallback",
			wantVPNDetected: "CloudflareWARP",
			wantFailures:    0,
			wantLatencyMs:   4.0,
		},
		{
			name:            "10051 + VPN detected but neither NCSI is Internet -> failure",
			dialErr:         windows.WSAENETUNREACH,
			vpnName:         "vpn kantor",
			vpnIfIndex:      55,
			ncsiByIfIndex:   map[uint32]bool{11: false, 55: false},
			wantState:       StateDown,
			wantProbeMode:   "vpn_fallback",
			wantVPNDetected: "vpn kantor",
			wantFailures:    1,
			wantLatencyMs:   0,
		},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			cfg := config.DefaultConfig()
			cfg.PrimaryAdapter = ""
			cfg.SecondaryAdapter = "Wi-Fi"
			cfg.FailoverThreshold = 1

			ifIndex := uint32(11)
			if tc.dialErr == windows.WSAEACCES {
				ifIndex = 10
			}

			prober := NewProber(cfg, nil)
			mock := &MockProbeOps{
				AdapterDetail: &routing.AdapterDetail{
					Name:        "Wi-Fi",
					IfIndex:     ifIndex,
					OperStatus:  1,
					IPv4:        net.ParseIP("192.168.1.73"),
					GatewayIPv4: net.ParseIP("192.168.1.1"),
					Metric:      0,
				},
				PingLatency:   4.0,
				DialErr:       tc.dialErr,
				VPNName:       tc.vpnName,
				VPNIfIndex:    tc.vpnIfIndex,
				NCSIByIfIndex: tc.ncsiByIfIndex,
			}
			prober.SetProbeOps(mock)

			prober.ProbeAll()

			st := prober.GetStats(cfg.SecondaryAdapter)
			if st == nil {
				t.Fatalf("expected stats for %s", cfg.SecondaryAdapter)
			}
			if st.State != tc.wantState {
				t.Errorf("State = %s, want %s (lastErr=%q)", st.State, tc.wantState, st.LastError)
			}
			if st.ProbeMode != tc.wantProbeMode {
				t.Errorf("ProbeMode = %q, want %q", st.ProbeMode, tc.wantProbeMode)
			}
			if st.VPNDetected != tc.wantVPNDetected {
				t.Errorf("VPNDetected = %q, want %q", st.VPNDetected, tc.wantVPNDetected)
			}
			if st.ConsecutiveFailures != tc.wantFailures {
				t.Errorf("ConsecutiveFailures = %d, want %d", st.ConsecutiveFailures, tc.wantFailures)
			}
			if tc.wantState == StateHealthy && st.LatencyMs != tc.wantLatencyMs {
				t.Errorf("LatencyMs = %v, want %v", st.LatencyMs, tc.wantLatencyMs)
			}
		})
	}
}

func TestDetectVPNFromAdapters(t *testing.T) {
	tests := []struct {
		name         string
		adapters     []routing.AdapterDetail
		ncsiInternet map[uint32]bool
		wantName     string
		wantIfIndex  uint32
	}{
		{
			name: "prefers active PPP adapter with NCSI Internet over idle keyword adapter",
			adapters: []routing.AdapterDetail{
				{Name: "Wi-Fi", IfIndex: 11, IfType: 71, OperStatus: 1, IsVirtualOrTunnel: false},
				{Name: "Tailscale", IfIndex: 7, IfType: 53, OperStatus: 1, IsVirtualOrTunnel: true},
				{Name: "Office Dialup", Description: "WAN Miniport (IKEv2)", IfIndex: 55, IfType: 23, OperStatus: 1, IsVirtualOrTunnel: true},
				{Name: "Down PPP", IfIndex: 56, IfType: 23, OperStatus: 2, IsVirtualOrTunnel: true},
			},
			ncsiInternet: map[uint32]bool{55: true},
			wantName:     "Office Dialup",
			wantIfIndex:  55,
		},
		{
			name: "accepts up PPP adapter lacking vpn keyword when NCSI is false",
			adapters: []routing.AdapterDetail{
				{Name: "Corporate Link", Description: "WAN Miniport (SSTP)", IfIndex: 60, IfType: 23, OperStatus: 1, IsVirtualOrTunnel: true},
			},
			ncsiInternet: map[uint32]bool{},
			wantName:     "Corporate Link",
			wantIfIndex:  60,
		},
		{
			name: "generic virtual adapter with NCSI Internet is picked",
			adapters: []routing.AdapterDetail{
				{Name: "vEthernet (Default Switch)", Description: "Hyper-V Virtual Ethernet Adapter", IfIndex: 20, IfType: 6, OperStatus: 1, IsVirtualOrTunnel: true},
				{Name: "ZeroTier One", Description: "ZeroTier Virtual Port", IfIndex: 14, IfType: 6, OperStatus: 1, IsVirtualOrTunnel: true},
				{Name: "Ethernet 3", Description: "Cisco AnyConnect Secure Mobility Client Virtual Miniport Adapter", IfIndex: 42, IfType: 6, OperStatus: 1, IsVirtualOrTunnel: true},
			},
			ncsiInternet: map[uint32]bool{42: true},
			wantName:     "Ethernet 3",
			wantIfIndex:  42,
		},
		{
			name: "generic virtual adapter without NCSI Internet is not picked",
			adapters: []routing.AdapterDetail{
				{Name: "vEthernet (Default Switch)", Description: "Hyper-V Virtual Ethernet Adapter", IfIndex: 20, IfType: 6, OperStatus: 1, IsVirtualOrTunnel: true},
				{Name: "Ethernet 4", Description: "PANGP Virtual Ethernet Adapter", IfIndex: 43, IfType: 6, OperStatus: 1, IsVirtualOrTunnel: true},
			},
			ncsiInternet: map[uint32]bool{},
			wantName:     "",
			wantIfIndex:  0,
		},
		{
			name: "WARP is still preferred over generic virtual adapter with NCSI Internet",
			adapters: []routing.AdapterDetail{
				{Name: "Ethernet 3", Description: "Cisco AnyConnect Secure Mobility Client Virtual Miniport Adapter", IfIndex: 42, IfType: 6, OperStatus: 1, IsVirtualOrTunnel: true},
				{Name: "CloudflareWARP", Description: "Cloudflare WARP", IfIndex: 31, IfType: 53, OperStatus: 1, IsVirtualOrTunnel: true},
			},
			ncsiInternet: map[uint32]bool{42: true},
			wantName:     "CloudflareWARP",
			wantIfIndex:  31,
		},
		{
			name: "Tailscale up without NCSI + best interface = physical is not chosen",
			adapters: []routing.AdapterDetail{
				{Name: "Wi-Fi", IfIndex: 12, IfType: 71, OperStatus: 1, IsVirtualOrTunnel: false},
				{Name: "Tailscale", Description: "Tailscale Tunnel", IfIndex: 99, IfType: 53, OperStatus: 1, IsVirtualOrTunnel: true},
				{Name: "WireGuard Tunnel", Description: "WireGuard", IfIndex: 88, IfType: 53, OperStatus: 1, IsVirtualOrTunnel: true},
				{Name: "Corp VPN", Description: "OpenVPN Tap", IfIndex: 77, IfType: 6, OperStatus: 1, IsVirtualOrTunnel: true},
			},
			ncsiInternet: map[uint32]bool{},
			wantName:     "",
			wantIfIndex:  0,
		},
		{
			name: "Tailscale with NCSI Internet (exit node) is chosen",
			adapters: []routing.AdapterDetail{
				{Name: "Wi-Fi", IfIndex: 12, IfType: 71, OperStatus: 1, IsVirtualOrTunnel: false},
				{Name: "Tailscale", Description: "Tailscale Tunnel", IfIndex: 99, IfType: 53, OperStatus: 1, IsVirtualOrTunnel: true},
			},
			ncsiInternet: map[uint32]bool{99: true},
			wantName:     "Tailscale",
			wantIfIndex:  99,
		},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			name, idx := detectVPNFromAdapters(tc.adapters, func(ifIndex uint32) (bool, error) {
				return tc.ncsiInternet[ifIndex], nil
			})
			if name != tc.wantName || idx != tc.wantIfIndex {
				t.Fatalf("detectVPNFromAdapters() = (%q, %d), want (%q, %d)", name, idx, tc.wantName, tc.wantIfIndex)
			}
		})
	}
}

func TestDetectVPNFromBestInterface_NoTailscaleWithoutNCSI(t *testing.T) {
	tests := []struct {
		name         string
		bestIdx      uint32
		bestErr      error
		adapters     []routing.AdapterDetail
		ncsiInternet map[uint32]bool
		wantName     string
		wantIfIndex  uint32
	}{
		{
			name:    "Tailscale without NCSI + best interface = physical -> not chosen",
			bestIdx: 12,
			adapters: []routing.AdapterDetail{
				{Name: "Wi-Fi", IfIndex: 12, IfType: 71, OperStatus: 1, IsVirtualOrTunnel: false},
				{Name: "Tailscale", Description: "Tailscale Tunnel", IfIndex: 99, IfType: 53, OperStatus: 1, IsVirtualOrTunnel: true},
			},
			ncsiInternet: map[uint32]bool{},
			wantName:     "",
			wantIfIndex:  0,
		},
		{
			name:    "Tailscale with NCSI Internet + best interface = physical -> chosen",
			bestIdx: 12,
			adapters: []routing.AdapterDetail{
				{Name: "Wi-Fi", IfIndex: 12, IfType: 71, OperStatus: 1, IsVirtualOrTunnel: false},
				{Name: "Tailscale", Description: "Tailscale Tunnel", IfIndex: 99, IfType: 53, OperStatus: 1, IsVirtualOrTunnel: true},
			},
			ncsiInternet: map[uint32]bool{99: true},
			wantName:     "Tailscale",
			wantIfIndex:  99,
		},
		{
			name:    "RAS PPP without NCSI + best interface = physical -> chosen as fallback",
			bestIdx: 12,
			adapters: []routing.AdapterDetail{
				{Name: "Wi-Fi", IfIndex: 12, IfType: 71, OperStatus: 1, IsVirtualOrTunnel: false},
				{Name: "Tailscale", Description: "Tailscale Tunnel", IfIndex: 99, IfType: 53, OperStatus: 1, IsVirtualOrTunnel: true},
				{Name: "Office Dialup", Description: "WAN Miniport (IKEv2)", IfIndex: 55, IfType: 23, OperStatus: 1, IsVirtualOrTunnel: true},
			},
			ncsiInternet: map[uint32]bool{},
			wantName:     "Office Dialup",
			wantIfIndex:  55,
		},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			name, idx := detectVPNFromBestInterface(tc.bestIdx, tc.bestErr, 12, tc.adapters, func(ifIndex uint32) (bool, error) {
				return tc.ncsiInternet[ifIndex], nil
			})
			if name != tc.wantName || idx != tc.wantIfIndex {
				t.Fatalf("got (%q, %d), want (%q, %d)", name, idx, tc.wantName, tc.wantIfIndex)
			}
		})
	}
}

// blockingOps parks GetAdapterDetail until released, simulating an in-flight probe cycle.
type blockingOps struct {
	ProbeOps
	entered chan struct{}
	release chan struct{}
}

func (b *blockingOps) GetAdapterDetail(string) (*routing.AdapterDetail, error) {
	select {
	case b.entered <- struct{}{}:
	default:
	}
	<-b.release
	return nil, errors.New("no link")
}

func TestStopWaitsForInFlightCycleAndDropsItsResult(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.PrimaryAdapter = "FakePrimary"
	cfg.SecondaryAdapter = "FakeSecondary"
	p := NewProber(cfg, nil)
	ops := &blockingOps{entered: make(chan struct{}, 1), release: make(chan struct{})}
	p.SetProbeOps(ops)

	var callbacks atomic.Int32
	p.SetOnCycleDone(func(map[string]*InterfaceStats) { callbacks.Add(1) })

	p.Start()
	select {
	case <-ops.entered:
	case <-time.After(2 * time.Second):
		t.Fatal("probe cycle never started")
	}
	time.AfterFunc(100*time.Millisecond, func() { close(ops.release) })

	p.Stop() // must block until the in-flight cycle has finished
	if callbacks.Load() != 0 {
		t.Fatal("cycle result was delivered after Stop")
	}
	time.Sleep(300 * time.Millisecond)
	if n := callbacks.Load(); n != 0 {
		t.Fatalf("callback ran %d time(s) after Stop returned", n)
	}
}
