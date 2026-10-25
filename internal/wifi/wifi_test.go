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
