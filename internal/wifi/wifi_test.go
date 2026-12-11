package wifi

import (
	"errors"
	"testing"
)

func TestWifiProfilesCaching(t *testing.T) {
	mgr := NewWifiManager()

	callCount := 0
	mgr.SetFetchers(func() ([]string, error) {
		callCount++
		return []string{"Profile1", "Profile2"}, nil
	}, nil)

	// Call 1
	p1, err := mgr.ListProfiles()
	if err != nil || len(p1) != 2 {
		t.Fatalf("expected 2 profiles, got %v, err=%v", p1, err)
	}
	if callCount != 1 {
		t.Fatalf("expected 1 fetch, got %d", callCount)
	}

	// Call 2 immediately (should hit cache, callCount still 1)
	p2, err := mgr.ListProfiles()
	if err != nil || len(p2) != 2 {
		t.Fatalf("expected 2 profiles from cache")
	}
	if callCount != 1 {
		t.Fatalf("expected cached profiles without re-fetching, callCount=%d", callCount)
	}

	// RefreshProfiles should bypass cache
	_, _ = mgr.RefreshProfiles()
	if callCount != 2 {
		t.Fatalf("expected RefreshProfiles to increment fetch count, got %d", callCount)
	}
}

func TestWifiSSIDStatus(t *testing.T) {
	mgr := NewWifiManager()

	// 1. Connected state
	mgr.SetFetchers(nil, func(iface string) (string, string, error) {
		return "MyHomeWiFi", "connected", nil
	})

	ssid, status, err := mgr.GetCurrentSSID("Wi-Fi")
	if err != nil || status != "connected" || ssid != "MyHomeWiFi" {
		t.Errorf("expected connected MyHomeWiFi, got ssid=%s, status=%s", ssid, status)
	}

	// 2. Disconnected state
	mgr = NewWifiManager()
	mgr.SetFetchers(nil, func(iface string) (string, string, error) {
		return "", "disconnected", nil
	})
	ssid, status, err = mgr.GetCurrentSSID("Wi-Fi")
	if err != nil || status != "disconnected" || ssid != "" {
		t.Errorf("expected disconnected, got ssid=%s, status=%s", ssid, status)
	}

	// 3. Location permission needed -> unknown state
	mgr = NewWifiManager()
	mgr.SetFetchers(nil, func(iface string) (string, string, error) {
		return "Unknown (Location permission needed)", "unknown", errors.New("location denied")
	})
	ssid, status, _ = mgr.GetCurrentSSID("Wi-Fi")
	if status != "unknown" || ssid != "Unknown (Location permission needed)" {
		t.Errorf("expected unknown status with message, got ssid=%s, status=%s", ssid, status)
	}
}

func TestAdapterNameResolution(t *testing.T) {
	// Exact match must not be bypassed by prefix match
	// Verify "Ethernet" doesn't resolve to virtual "Ethernet 2"
	// (tested through internal/routing/adapters_test.go)
}

func TestWifiCurrentSignal(t *testing.T) {
	tests := []struct {
		name        string
		iface       string
		fetcher     func(iface string) (SignalInfo, error)
		wantErr     bool
		wantConn    bool
		wantPercent int
		wantRSSI    int
		wantHasRSSI bool
	}{
		{
			name:  "connected with rssi",
			iface: "Wi-Fi",
			fetcher: func(iface string) (SignalInfo, error) {
				if iface != "Wi-Fi" {
					t.Errorf("expected iface Wi-Fi, got %q", iface)
				}
				return SignalInfo{Connected: true, SignalPercent: 78, RSSIdBm: -56, HasRSSI: true}, nil
			},
			wantConn:    true,
			wantPercent: 78,
			wantRSSI:    -56,
			wantHasRSSI: true,
		},
		{
			name:  "clamps out of range signal percent",
			iface: "",
			fetcher: func(iface string) (SignalInfo, error) {
				return SignalInfo{Connected: true, SignalPercent: 140}, nil
			},
			wantConn:    true,
			wantPercent: 100,
		},
		{
			name:  "clamps negative signal percent",
			iface: "",
			fetcher: func(iface string) (SignalInfo, error) {
				return SignalInfo{Connected: true, SignalPercent: -12}, nil
			},
			wantConn:    true,
			wantPercent: 0,
		},
		{
			name:  "disconnected clears signal fields",
			iface: "Wi-Fi",
			fetcher: func(iface string) (SignalInfo, error) {
				return SignalInfo{Connected: false, SignalPercent: 50, RSSIdBm: -60, HasRSSI: true}, nil
			},
			wantConn: false,
		},
		{
			name:  "fetcher error",
			iface: "Wi-Fi",
			fetcher: func(iface string) (SignalInfo, error) {
				return SignalInfo{}, errors.New("wlan unavailable")
			},
			wantErr: true,
		},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			mgr := NewWifiManager()
			mgr.SetSignalFetcher(tc.fetcher)

			sig, err := mgr.GetCurrentSignal(tc.iface)
			if tc.wantErr {
				if err == nil {
					t.Fatalf("expected error, got nil")
				}
				return
			}
			if err != nil {
				t.Fatalf("unexpected error: %v", err)
			}
			if sig.Connected != tc.wantConn {
				t.Errorf("Connected = %v, want %v", sig.Connected, tc.wantConn)
			}
			if sig.SignalPercent != tc.wantPercent {
				t.Errorf("SignalPercent = %d, want %d", sig.SignalPercent, tc.wantPercent)
			}
			if sig.HasRSSI != tc.wantHasRSSI || sig.RSSIdBm != tc.wantRSSI {
				t.Errorf("RSSI = (%d, %v), want (%d, %v)", sig.RSSIdBm, sig.HasRSSI, tc.wantRSSI, tc.wantHasRSSI)
			}
		})
	}
}
