package wifi

import (
	"errors"
	"testing"
	"time"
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

func TestDedupeVisibleNetworks(t *testing.T) {
	got := dedupeVisibleNetworks([]VisibleNetwork{
		{SSID: "", SignalPercent: 90},
		{SSID: "\x00\x00", SignalPercent: 90},
		{SSID: "Cafe_WiFi", SignalPercent: 40, HasProfile: false, Connected: false},
		{SSID: "Cafe_WiFi", SignalPercent: 75, HasProfile: true, Connected: false},
		{SSID: "Cafe_WiFi", SignalPercent: 55, HasProfile: false, Connected: false},
		{SSID: "Home_5G", SignalPercent: 60, HasProfile: true, Connected: true},
		{SSID: "Home_5G", SignalPercent: 120, HasProfile: false, Connected: false},
		{SSID: "WeakNet", SignalPercent: -5, HasProfile: false, Connected: false},
	})

	if len(got) != 3 {
		t.Fatalf("expected 3 deduped networks, got %d: %+v", len(got), got)
	}

	// Connected first, then strongest signal desc
	if got[0].SSID != "Home_5G" || got[0].SignalPercent != 100 || !got[0].HasProfile || !got[0].Connected {
		t.Errorf("unexpected entry[0]: %+v", got[0])
	}
	if got[1].SSID != "Cafe_WiFi" || got[1].SignalPercent != 75 || !got[1].HasProfile || got[1].Connected {
		t.Errorf("unexpected entry[1]: %+v", got[1])
	}
	if got[2].SSID != "WeakNet" || got[2].SignalPercent != 0 {
		t.Errorf("unexpected entry[2]: %+v", got[2])
	}
}

func TestScanVisibleNetworksCachingAndThrottle(t *testing.T) {
	now := time.Date(2026, 12, 11, 12, 0, 0, 0, time.UTC)
	mgr := NewWifiManager()
	mgr.nowFn = func() time.Time { return now }

	var scanCalls int
	var triggerHistory []bool
	mgr.SetNetworkScanner(nil)
	mgr.nativeNetworkScanner = func(iface string, triggerScan bool) ([]VisibleNetwork, error) {
		scanCalls++
		triggerHistory = append(triggerHistory, triggerScan)
		return []VisibleNetwork{
			{SSID: "Office", SignalPercent: 80, HasProfile: true},
		}, nil
	}

	// t=0: triggers WlanScan and caches result
	nets, err := mgr.ScanVisibleNetworks("Wi-Fi")
	if err != nil || len(nets) != 1 {
		t.Fatalf("t=0 scan failed: nets=%+v err=%v", nets, err)
	}
	if scanCalls != 1 || len(triggerHistory) != 1 || !triggerHistory[0] {
		t.Fatalf("expected 1 scan with triggerScan=true, got calls=%d triggers=%v", scanCalls, triggerHistory)
	}

	// t=5s: hits cache, no native call
	now = now.Add(5 * time.Second)
	if _, err := mgr.ScanVisibleNetworks("Wi-Fi"); err != nil {
		t.Fatalf("t=5s scan failed: %v", err)
	}
	if scanCalls != 1 {
		t.Fatalf("expected cached result at t=5s, got calls=%d", scanCalls)
	}

	// t=10s: cache expired, native called with triggerScan=false (< 30s)
	now = now.Add(5 * time.Second)
	if _, err := mgr.ScanVisibleNetworks("Wi-Fi"); err != nil {
		t.Fatalf("t=10s scan failed: %v", err)
	}
	if scanCalls != 2 || triggerHistory[1] {
		t.Fatalf("expected 2nd scan with triggerScan=false, got calls=%d triggers=%v", scanCalls, triggerHistory)
	}

	// t=30s: cache expired AND 30s cooldown elapsed -> triggerScan=true
	now = now.Add(20 * time.Second)
	if _, err := mgr.ScanVisibleNetworks("Wi-Fi"); err != nil {
		t.Fatalf("t=30s scan failed: %v", err)
	}
	if scanCalls != 3 || !triggerHistory[2] {
		t.Fatalf("expected 3rd scan with triggerScan=true, got calls=%d triggers=%v", scanCalls, triggerHistory)
	}

	// Error is not cached and propagates ErrVisibilityDenied
	mgr.SetNetworkScanner(func(string) ([]VisibleNetwork, error) {
		return nil, ErrVisibilityDenied
	})
	if _, err := mgr.ScanVisibleNetworks("Wi-Fi"); !errors.Is(err, ErrVisibilityDenied) {
		t.Fatalf("expected ErrVisibilityDenied, got %v", err)
	}
}

func TestConnectInvalidatesSSIDAndScanCachesEvenOnError(t *testing.T) {
	mgr := NewWifiManager()
	ssidCalls := 0
	currentSSID := "PT DAK 5G v2"
	mgr.SetFetchers(nil, func(string) (string, string, error) {
		ssidCalls++
		return currentSSID, "connected", nil
	})

	scanCalls := 0
	mgr.SetNetworkScanner(func(string) ([]VisibleNetwork, error) {
		scanCalls++
		return []VisibleNetwork{{SSID: currentSSID, SignalPercent: 80, Connected: true}}, nil
	})

	// Populate both caches
	gotSSID, _, err := mgr.GetCurrentSSID("Wi-Fi")
	if err != nil || gotSSID != "PT DAK 5G v2" || ssidCalls != 1 {
		t.Fatalf("initial GetCurrentSSID = (%q, %v), calls=%d", gotSSID, err, ssidCalls)
	}
	if _, err := mgr.ScanVisibleNetworks("Wi-Fi"); err != nil || scanCalls != 1 {
		t.Fatalf("initial ScanVisibleNetworks err=%v calls=%d", err, scanCalls)
	}

	// Simulate a failed Connect attempt where Windows actually switched SSIDs
	mgr.SetConnectHandler(func(string, string, string) error {
		currentSSID = "PT DAK 5G"
		return errors.New("connect aborted")
	})

	if err := mgr.Connect("PT DAK 5G", "", "Wi-Fi"); err == nil {
		t.Fatalf("expected Connect error")
	}

	gotSSID, _, err = mgr.GetCurrentSSID("Wi-Fi")
	if err != nil || gotSSID != "PT DAK 5G" || ssidCalls != 2 {
		t.Fatalf("expected cache invalidated after failed Connect, got (%q, %v), calls=%d", gotSSID, err, ssidCalls)
	}
	if _, err := mgr.ScanVisibleNetworks("Wi-Fi"); err != nil || scanCalls != 2 {
		t.Fatalf("expected scan cache invalidated after Connect, err=%v calls=%d", err, scanCalls)
	}
}
