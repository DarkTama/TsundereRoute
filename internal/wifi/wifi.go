package wifi

import (
	"bufio"
	"bytes"
	"fmt"
	"runtime"
	"strings"
	"sync"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/routing"
	"github.com/DarkTama/TsundereRoute/internal/sysexec"
)

// NetworkInfo represents an available Wi-Fi network
type NetworkInfo struct {
	SSID           string `json:"ssid"`
	NetworkType    string `json:"network_type"`
	Authentication string `json:"authentication"`
	Encryption     string `json:"encryption"`
	SignalPercent  int    `json:"signal_percent"`
}

// SignalInfo represents the current Wi-Fi connection's signal quality.
type SignalInfo struct {
	Connected     bool `json:"connected"`
	SignalPercent int  `json:"signal_percent"`
	RSSIdBm       int  `json:"rssi_dbm,omitempty"`
	HasRSSI       bool `json:"has_rssi,omitempty"`
}

func clampSignalPercent(v int) int {
	if v < 0 {
		return 0
	}
	if v > 100 {
		return 100
	}
	return v
}

// WifiManager handles Wi-Fi connections, profiles, and scanning
type WifiManager struct {
	mu sync.Mutex

	cachedProfiles  []string
	lastProfileScan time.Time

	cachedSSID       string
	cachedSSIDStatus string // "connected" | "disconnected" | "unknown"
	lastSSIDCheck    time.Time

	// Custom profile fetcher for testing
	profileFetcher func() ([]string, error)
	ssidFetcher    func(iface string) (string, string, error)
	signalFetcher  func(iface string) (SignalInfo, error)
	connectHandler func(profile, ssid, iface string) error
}

// NewWifiManager creates a new WifiManager instance
func NewWifiManager() *WifiManager {
	return &WifiManager{
		cachedSSIDStatus: "disconnected",
	}
}

// SetFetchers allows setting mock fetchers for unit testing
func (w *WifiManager) SetFetchers(
	pf func() ([]string, error),
	sf func(iface string) (string, string, error),
) {
	w.mu.Lock()
	defer w.mu.Unlock()
	w.profileFetcher = pf
	w.ssidFetcher = sf
}

// SetConnectHandler sets a mock connect handler for unit testing
func (w *WifiManager) SetConnectHandler(ch func(profile, ssid, iface string) error) {
	w.mu.Lock()
	defer w.mu.Unlock()
	w.connectHandler = ch
}

// SetSignalFetcher sets a mock signal fetcher for unit testing.
func (w *WifiManager) SetSignalFetcher(sf func(iface string) (SignalInfo, error)) {
	w.mu.Lock()
	defer w.mu.Unlock()
	w.signalFetcher = sf
}

// GetCurrentSignal returns the current connection's signal quality (0-100) and
// optional RSSI (dBm) for the given Wi-Fi interface (or any connected WLAN
// interface when iface is empty).
func (w *WifiManager) GetCurrentSignal(iface string) (SignalInfo, error) {
	w.mu.Lock()
	sf := w.signalFetcher
	w.mu.Unlock()

	var sig SignalInfo
	var err error
	if sf != nil {
		sig, err = sf(iface)
	} else {
		sig, err = queryCurrentSignalNative(iface)
	}
	if err != nil || !sig.Connected {
		return SignalInfo{}, err
	}
	sig.SignalPercent = clampSignalPercent(sig.SignalPercent)
	return sig, nil
}

// ListProfiles returns all configured Wi-Fi profiles, cached for up to 30 seconds
func (w *WifiManager) ListProfiles() ([]string, error) {
	w.mu.Lock()
	defer w.mu.Unlock()

	if time.Since(w.lastProfileScan) < 30*time.Second && len(w.cachedProfiles) > 0 {
		return append([]string(nil), w.cachedProfiles...), nil
	}

	if w.profileFetcher != nil {
		p, err := w.profileFetcher()
		if err == nil {
			w.cachedProfiles = p
			w.lastProfileScan = time.Now()
		}
		return p, err
	}

	if runtime.GOOS != "windows" {
		w.cachedProfiles = []string{"DemoHotspot", "HomeWifi"}
		w.lastProfileScan = time.Now()
		return w.cachedProfiles, nil
	}

	cmd := sysexec.Command("netsh", "wlan", "show", "profiles")
	out, err := cmd.Output()
	if err != nil {
		if len(w.cachedProfiles) > 0 {
			return append([]string(nil), w.cachedProfiles...), nil
		}
		return nil, fmt.Errorf("failed to run netsh wlan show profiles: %w", err)
	}

	var profiles []string
	scanner := bufio.NewScanner(bytes.NewReader(out))
	for scanner.Scan() {
		line := strings.TrimSpace(scanner.Text())
		if strings.Contains(line, ":") {
			parts := strings.SplitN(line, ":", 2)
			left := strings.ToLower(strings.TrimSpace(parts[0]))
			if strings.Contains(left, "all user profile") || strings.Contains(left, "user profile") {
				name := strings.TrimSpace(parts[1])
				if name != "" {
					profiles = append(profiles, name)
				}
			}
		}
	}

	w.cachedProfiles = profiles
	w.lastProfileScan = time.Now()
	return profiles, nil
}

// RefreshProfiles forces a cache refresh for profiles
func (w *WifiManager) RefreshProfiles() ([]string, error) {
	w.mu.Lock()
	w.lastProfileScan = time.Time{} // Invalidate cache
	w.mu.Unlock()
	return w.ListProfiles()
}

// GetCurrentSSID returns the currently connected SSID and its status:
// status: "connected" | "disconnected" | "unknown"
func (w *WifiManager) GetCurrentSSID(iface string) (ssid string, status string, err error) {
	w.mu.Lock()
	defer w.mu.Unlock()

	// Use cache if within 10 seconds
	if time.Since(w.lastSSIDCheck) < 10*time.Second && w.lastSSIDCheck != (time.Time{}) {
		return w.cachedSSID, w.cachedSSIDStatus, nil
	}

	if w.ssidFetcher != nil {
		s, st, err := w.ssidFetcher(iface)
		if err == nil {
			w.cachedSSID = s
			w.cachedSSIDStatus = st
			w.lastSSIDCheck = time.Now()
		}
		return s, st, err
	}

	if runtime.GOOS != "windows" {
		w.cachedSSID = "Connected-Wi-Fi"
		w.cachedSSIDStatus = "connected"
		w.lastSSIDCheck = time.Now()
		return w.cachedSSID, w.cachedSSIDStatus, nil
	}

	// 1. Check adapter OperStatus natively (zero subprocesses)
	detail, errDetail := routing.ResolveAdapterDetail(iface)
	if errDetail == nil && detail != nil {
		if detail.OperStatus != 1 || detail.IPv4 == nil {
			w.cachedSSID = ""
			w.cachedSSIDStatus = "disconnected"
			w.lastSSIDCheck = time.Now()
			return "", "disconnected", nil
		}
	}

	// 2. Wi-Fi adapter is physically Up. Attempt to get SSID.
	// First, try netsh wlan show interfaces
	args := []string{"wlan", "show", "interfaces"}
	if iface != "" {
		args = append(args, fmt.Sprintf("interface=%s", iface))
	}

	cmd := sysexec.Command("netsh", args...)
	out, err := cmd.CombinedOutput()
	outStr := string(out)

	// Check if netsh failed with Location permission error
	locationDenied := strings.Contains(strings.ToLower(outStr), "location permission") ||
		strings.Contains(strings.ToLower(outStr), "error 5")

	if err == nil && !locationDenied {
		scanner := bufio.NewScanner(bytes.NewReader(out))
		var foundSSID string
		var stateConnected bool

		for scanner.Scan() {
			line := strings.TrimSpace(scanner.Text())
			if strings.HasPrefix(line, "State") && strings.Contains(line, ":") {
				parts := strings.SplitN(line, ":", 2)
				if len(parts) == 2 && strings.TrimSpace(parts[1]) == "connected" {
					stateConnected = true
				}
			}
			if strings.HasPrefix(line, "SSID") && !strings.HasPrefix(line, "BSSID") && strings.Contains(line, ":") {
				parts := strings.SplitN(line, ":", 2)
				if len(parts) == 2 {
					foundSSID = strings.TrimSpace(parts[1])
				}
			}
		}

		if stateConnected && foundSSID != "" {
			w.cachedSSID = foundSSID
			w.cachedSSIDStatus = "connected"
			w.lastSSIDCheck = time.Now()
			return foundSSID, "connected", nil
		} else if !stateConnected {
			w.cachedSSID = ""
			w.cachedSSIDStatus = "disconnected"
			w.lastSSIDCheck = time.Now()
			return "", "disconnected", nil
		}
	}

	// 3. Fallback: Query Windows Network Connection Profile (does NOT require Location permission)
	if detail != nil && detail.IfIndex > 0 {
		psCmd := sysexec.Command("powershell", "-NoProfile", "-NonInteractive", "-Command",
			fmt.Sprintf("(Get-NetConnectionProfile -InterfaceIndex %d).Name", detail.IfIndex),
		)
		psOut, psErr := psCmd.Output()
		if psErr == nil {
			profileName := strings.TrimSpace(string(psOut))
			if profileName != "" {
				w.cachedSSID = profileName
				w.cachedSSIDStatus = "connected"
				w.lastSSIDCheck = time.Now()
				return profileName, "connected", nil
			}
		}
	}

	// 4. If adapter is Up but SSID could not be read due to location permission
	if locationDenied {
		w.cachedSSID = "Unknown (Location permission needed)"
		w.cachedSSIDStatus = "unknown"
		w.lastSSIDCheck = time.Now()
		return w.cachedSSID, "unknown", nil
	}

	w.cachedSSID = ""
	w.cachedSSIDStatus = "disconnected"
	w.lastSSIDCheck = time.Now()
	return "", "disconnected", nil
}

// Connect attempts to connect to a Wi-Fi network using an existing profile
func (w *WifiManager) Connect(profileName string, ssid string, iface string) error {
	w.mu.Lock()
	ch := w.connectHandler
	if ch != nil {
		w.lastSSIDCheck = time.Time{}
		w.mu.Unlock()
		return ch(profileName, ssid, iface)
	}
	defer w.mu.Unlock()

	if runtime.GOOS != "windows" {
		return nil
	}

	args := []string{"wlan", "connect", fmt.Sprintf("name=%s", profileName)}
	if ssid != "" {
		args = append(args, fmt.Sprintf("ssid=%s", ssid))
	}
	if iface != "" {
		args = append(args, fmt.Sprintf("interface=%s", iface))
	}

	cmd := sysexec.Command("netsh", args...)
	out, err := cmd.CombinedOutput()
	if err != nil {
		return fmt.Errorf("failed to connect Wi-Fi (%s): %w", strings.TrimSpace(string(out)), err)
	}

	// Invalidate SSID cache so next check queries immediately
	w.lastSSIDCheck = time.Time{}
	return nil
}

// Disconnect disconnects from the currently connected Wi-Fi network
func (w *WifiManager) Disconnect(iface string) error {
	w.mu.Lock()
	defer w.mu.Unlock()

	if runtime.GOOS != "windows" {
		return nil
	}

	args := []string{"wlan", "disconnect"}
	if iface != "" {
		args = append(args, fmt.Sprintf("interface=%s", iface))
	}

	cmd := sysexec.Command("netsh", args...)
	out, err := cmd.CombinedOutput()
	if err != nil {
		return fmt.Errorf("failed to disconnect Wi-Fi (%s): %w", strings.TrimSpace(string(out)), err)
	}

	w.lastSSIDCheck = time.Time{}
	return nil
}
