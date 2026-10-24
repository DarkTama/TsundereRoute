package wifi

import (
	"bufio"
	"bytes"
	"fmt"
	"os/exec"
	"runtime"
	"strings"
	"sync"
)

// NetworkInfo represents an available Wi-Fi network
type NetworkInfo struct {
	SSID           string `json:"ssid"`
	NetworkType    string `json:"network_type"`
	Authentication string `json:"authentication"`
	Encryption     string `json:"encryption"`
	SignalPercent  int    `json:"signal_percent"`
}

// WifiManager handles Wi-Fi connections, profiles, and scanning
type WifiManager struct {
	mu sync.Mutex
}

// NewWifiManager creates a new WifiManager instance
func NewWifiManager() *WifiManager {
	return &WifiManager{}
}

// ListProfiles returns all configured Wi-Fi profiles on the system
func (w *WifiManager) ListProfiles() ([]string, error) {
	if runtime.GOOS != "windows" {
		return []string{"DemoHotspot", "HomeWifi"}, nil
	}

	cmd := exec.Command("netsh", "wlan", "show", "profiles")
	out, err := cmd.Output()
	if err != nil {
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

	return profiles, nil
}

// ScanNetworks returns list of visible wireless networks (requires elevation on modern Win11)
func (w *WifiManager) ScanNetworks() ([]string, error) {
	if runtime.GOOS != "windows" {
		return []string{"DemoHotspot", "HomeWifi"}, nil
	}

	cmd := exec.Command("netsh", "wlan", "show", "networks")
	out, err := cmd.Output()
	if err != nil {
		return nil, fmt.Errorf("failed to scan networks via netsh: %w", err)
	}

	var ssids []string
	scanner := bufio.NewScanner(bytes.NewReader(out))
	for scanner.Scan() {
		line := strings.TrimSpace(scanner.Text())
		if strings.HasPrefix(line, "SSID") && strings.Contains(line, ":") {
			parts := strings.SplitN(line, ":", 2)
			if len(parts) == 2 {
				name := strings.TrimSpace(parts[1])
				if name != "" {
					ssids = append(ssids, name)
				}
			}
		}
	}

	return ssids, nil
}

// Connect attempts to connect to a Wi-Fi network using an existing profile
func (w *WifiManager) Connect(profileName string, ssid string, iface string) error {
	w.mu.Lock()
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

	cmd := exec.Command("netsh", args...)
	out, err := cmd.CombinedOutput()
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

	cmd := exec.Command("netsh", args...)
	out, err := cmd.CombinedOutput()
	if err != nil {
		return fmt.Errorf("failed to disconnect Wi-Fi (%s): %w", strings.TrimSpace(string(out)), err)
	}

	return nil
}

// GetCurrentSSID returns the currently connected SSID on Wi-Fi
func (w *WifiManager) GetCurrentSSID(iface string) (string, error) {
	if runtime.GOOS != "windows" {
		return "Connected-Wi-Fi", nil
	}

	args := []string{"wlan", "show", "interfaces"}
	if iface != "" {
		args = append(args, fmt.Sprintf("interface=%s", iface))
	}

	cmd := exec.Command("netsh", args...)
	out, err := cmd.Output()
	if err != nil {
		return "", fmt.Errorf("failed to query wlan interfaces: %w", err)
	}

	scanner := bufio.NewScanner(bytes.NewReader(out))
	for scanner.Scan() {
		line := strings.TrimSpace(scanner.Text())
		// Look for "SSID                   : <SSID>"
		// Note: "BSSID" also exists, so check exact prefix "SSID"
		if strings.HasPrefix(line, "SSID") && !strings.HasPrefix(line, "BSSID") {
			parts := strings.SplitN(line, ":", 2)
			if len(parts) == 2 {
				return strings.TrimSpace(parts[1]), nil
			}
		}
	}

	return "", nil
}
