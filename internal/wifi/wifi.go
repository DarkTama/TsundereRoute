package wifi

import (
	"bufio"
	"bytes"
	"cmp"
	"errors"
	"fmt"
	"runtime"
	"slices"
	"strings"
	"sync"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/routing"
	"github.com/DarkTama/TsundereRoute/internal/sysexec"
)

const (
	visibleNetworkCacheTTL = 9 * time.Second
	wlanScanCooldown       = 30 * time.Second
)

// ErrVisibilityDenied indicates Windows denied Wi-Fi scan/visibility access
// (for example, Windows Location privacy consent is off or unavailable).
var ErrVisibilityDenied = errors.New("wifi visibility denied (location permission required)")

// VisibleNetwork represents a Wi-Fi network currently in range on an interface.
type VisibleNetwork struct {
	SSID          string `json:"ssid"`
	SignalPercent int    `json:"signal_percent"`
	HasProfile    bool   `json:"has_profile"`
	Connected     bool   `json:"connected"`
}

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

	cachedNetworks      []VisibleNetwork
	cachedNetworksIface string
	lastNetworkScan     time.Time
	lastWlanScan        time.Time

	// Custom fetchers for testing
	profileFetcher       func() ([]string, error)
	ssidFetcher          func(iface string) (string, string, error)
	signalFetcher        func(iface string) (SignalInfo, error)
	networkScanner       func(iface string) ([]VisibleNetwork, error)
	nativeNetworkScanner func(iface string, triggerScan bool) ([]VisibleNetwork, error)
	connectHandler       func(profile, ssid, iface string) error
	nowFn                func() time.Time
}

// NewWifiManager creates a new WifiManager instance
func NewWifiManager() *WifiManager {
	return &WifiManager{
		cachedSSIDStatus:     "disconnected",
		nativeNetworkScanner: scanVisibleNetworksNative,
		nowFn:                time.Now,
	}
}

func (w *WifiManager) now() time.Time {
	if w.nowFn != nil {
		return w.nowFn()
	}
	return time.Now()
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

// SetNetworkScanner sets a mock visible-network scanner for unit testing.
func (w *WifiManager) SetNetworkScanner(fn func(iface string) ([]VisibleNetwork, error)) {
	w.mu.Lock()
	defer w.mu.Unlock()
	w.networkScanner = fn
	w.lastNetworkScan = time.Time{}
	w.cachedNetworks = nil
}

// ScanVisibleNetworks returns deduplicated visible Wi-Fi networks for iface
// (or the first available WLAN interface when iface is empty), cached for ~10s.
// Native scans request an asynchronous WlanScan refresh at most every 30s.
func (w *WifiManager) ScanVisibleNetworks(iface string) ([]VisibleNetwork, error) {
	w.mu.Lock()
	now := w.now()
	if !w.lastNetworkScan.IsZero() &&
		w.cachedNetworksIface == iface &&
		now.Sub(w.lastNetworkScan) < visibleNetworkCacheTTL {
		out := append([]VisibleNetwork(nil), w.cachedNetworks...)
		w.mu.Unlock()
		return out, nil
	}

	custom := w.networkScanner
	native := w.nativeNetworkScanner
	triggerScan := false
	if custom == nil {
		triggerScan = w.lastWlanScan.IsZero() || now.Sub(w.lastWlanScan) >= wlanScanCooldown
		if triggerScan {
			w.lastWlanScan = now
		}
	}
	w.mu.Unlock()

	var raw []VisibleNetwork
	var err error
	if custom != nil {
		raw, err = custom(iface)
	} else if native != nil {
		raw, err = native(iface, triggerScan)
	} else {
		raw, err = scanVisibleNetworksNative(iface, triggerScan)
	}
	if err != nil {
		w.mu.Lock()
		w.lastNetworkScan = time.Time{}
		w.cachedNetworks = nil
		w.mu.Unlock()
		return nil, err
	}

	deduped := dedupeVisibleNetworks(raw)

	w.mu.Lock()
	w.cachedNetworks = deduped
	w.cachedNetworksIface = iface
	w.lastNetworkScan = w.now()
	if w.ssidFetcher == nil && !w.lastSSIDCheck.IsZero() {
		for _, n := range deduped {
			if n.Connected && n.SSID != w.cachedSSID {
				w.lastSSIDCheck = time.Time{}
				break
			}
		}
	}
	out := append([]VisibleNetwork(nil), deduped...)
	w.mu.Unlock()
	return out, nil
}

// dedupeVisibleNetworks merges entries sharing an SSID, keeping the strongest
// signal and combining HasProfile / Connected flags.
func dedupeVisibleNetworks(entries []VisibleNetwork) []VisibleNetwork {
	bySSID := make(map[string]VisibleNetwork, len(entries))
	for _, entry := range entries {
		ssid := strings.TrimRight(entry.SSID, "\x00")
		if ssid == "" {
			continue
		}
		sig := clampSignalPercent(entry.SignalPercent)
		if existing, ok := bySSID[ssid]; ok {
			if sig > existing.SignalPercent {
				existing.SignalPercent = sig
			}
			existing.HasProfile = existing.HasProfile || entry.HasProfile
			existing.Connected = existing.Connected || entry.Connected
			bySSID[ssid] = existing
		} else {
			bySSID[ssid] = VisibleNetwork{
				SSID:          ssid,
				SignalPercent: sig,
				HasProfile:    entry.HasProfile,
				Connected:     entry.Connected,
			}
		}
	}

	out := make([]VisibleNetwork, 0, len(bySSID))
	for _, net := range bySSID {
		out = append(out, net)
	}
	slices.SortFunc(out, func(a, b VisibleNetwork) int {
		if a.Connected != b.Connected {
			if a.Connected {
				return -1
			}
			return 1
		}
		if a.SignalPercent != b.SignalPercent {
			return cmp.Compare(b.SignalPercent, a.SignalPercent)
		}
		return cmp.Compare(strings.ToLower(a.SSID), strings.ToLower(b.SSID))
	})
	return out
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
		w.lastNetworkScan = time.Time{}
		w.mu.Unlock()
		err := ch(profileName, ssid, iface)
		w.mu.Lock()
		w.lastSSIDCheck = time.Time{}
		w.lastNetworkScan = time.Time{}
		w.mu.Unlock()
		return err
	}
	defer w.mu.Unlock()

	w.lastSSIDCheck = time.Time{}
	w.lastNetworkScan = time.Time{}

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
	w.lastSSIDCheck = time.Time{}
	w.lastNetworkScan = time.Time{}
	if err != nil {
		return fmt.Errorf("failed to connect Wi-Fi (%s): %w", strings.TrimSpace(string(out)), err)
	}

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
	w.lastNetworkScan = time.Time{}
	return nil
}
