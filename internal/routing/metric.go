package routing

import (
	"bufio"
	"bytes"
	"fmt"
	"os/exec"
	"runtime"
	"strconv"
	"strings"
	"sync"
	"syscall"
)

// InterfaceInfo contains details about a network interface
type InterfaceInfo struct {
	Index  int    `json:"index"`
	Metric int    `json:"metric"`
	MTU    int    `json:"mtu"`
	State  string `json:"state"` // "connected" or "disconnected"
	Name   string `json:"name"`
}

// MetricManager manages Windows IPv4 interface metrics
type MetricManager struct {
	mu sync.Mutex

	primaryName             string
	secondaryName           string
	originalPrimaryMetric   int
	originalSecondaryMetric int
	hasBackedUpPrimary      bool
	hasBackedUpSecondary    bool
}

// NewMetricManager creates a new MetricManager
func NewMetricManager(primaryName, secondaryName string) *MetricManager {
	return &MetricManager{
		primaryName:   primaryName,
		secondaryName: secondaryName,
	}
}

// IsElevated checks whether the current process has Windows Administrator privileges
func IsElevated() bool {
	if runtime.GOOS != "windows" {
		return true // Allow simulated runs on non-windows
	}
	shell32 := syscall.NewLazyDLL("shell32.dll")
	isUserAnAdmin := shell32.NewProc("IsUserAnAdmin")
	ret, _, _ := isUserAnAdmin.Call()
	return ret != 0
}

// GetAllInterfaces queries all IPv4 interfaces using netsh
func GetAllInterfaces() ([]InterfaceInfo, error) {
	if runtime.GOOS != "windows" {
		return []InterfaceInfo{
			{Index: 1, Metric: 10, State: "connected", Name: "Ethernet"},
			{Index: 2, Metric: 50, State: "connected", Name: "Wi-Fi"},
		}, nil
	}

	cmd := exec.Command("netsh", "interface", "ipv4", "show", "interfaces")
	out, err := cmd.Output()
	if err != nil {
		return nil, fmt.Errorf("failed to query interfaces via netsh: %w", err)
	}

	var results []InterfaceInfo
	scanner := bufio.NewScanner(bytes.NewReader(out))

	// Skip header lines until separator
	seenSeparator := false
	for scanner.Scan() {
		line := strings.TrimSpace(scanner.Text())
		if !seenSeparator {
			if strings.HasPrefix(line, "---") {
				seenSeparator = true
			}
			continue
		}

		if line == "" {
			continue
		}

		fields := strings.Fields(line)
		if len(fields) < 5 {
			continue
		}

		idx, errIdx := strconv.Atoi(fields[0])
		met, errMet := strconv.Atoi(fields[1])
		mtu, errMtu := strconv.Atoi(fields[2])
		state := fields[3]
		name := strings.Join(fields[4:], " ")

		if errIdx == nil && errMet == nil && errMtu == nil {
			results = append(results, InterfaceInfo{
				Index:  idx,
				Metric: met,
				MTU:    mtu,
				State:  state,
				Name:   name,
			})
		}
	}

	return results, nil
}

// ResolveAdapterName resolves a configured adapter name (e.g. "Ethernet")
// to the actual Windows interface name (e.g. "Ethernet" or "Ethernet 2").
func ResolveAdapterName(configuredName string) (string, error) {
	if runtime.GOOS != "windows" {
		return configuredName, nil
	}

	ifaces, err := GetAllInterfaces()
	if err != nil {
		return configuredName, err
	}

	lowerTarget := strings.ToLower(strings.TrimSpace(configuredName))

	// 1. Exact match (case insensitive)
	for _, iface := range ifaces {
		if strings.ToLower(iface.Name) == lowerTarget {
			return iface.Name, nil
		}
	}

	// 2. Prefix match (e.g. "Ethernet 2" starts with "Ethernet")
	for _, iface := range ifaces {
		if strings.HasPrefix(strings.ToLower(iface.Name), lowerTarget) {
			return iface.Name, nil
		}
	}

	// 3. Substring match
	for _, iface := range ifaces {
		if strings.Contains(strings.ToLower(iface.Name), lowerTarget) {
			return iface.Name, nil
		}
	}

	return configuredName, fmt.Errorf("interface matching %q not found", configuredName)
}

// GetInterfaceMetric queries the current metric of a specific interface
func (m *MetricManager) GetInterfaceMetric(name string) (int, error) {
	if runtime.GOOS != "windows" {
		return 20, nil
	}

	realName, err := ResolveAdapterName(name)
	if err != nil {
		realName = name
	}

	cmd := exec.Command("netsh", "interface", "ipv4", "show", "interface", realName)
	out, err := cmd.Output()
	if err != nil {
		return 0, fmt.Errorf("failed to get interface %s: %w", realName, err)
	}

	scanner := bufio.NewScanner(bytes.NewReader(out))
	for scanner.Scan() {
		line := strings.TrimSpace(scanner.Text())
		if strings.HasPrefix(line, "Metric") {
			parts := strings.SplitN(line, ":", 2)
			if len(parts) == 2 {
				val := strings.TrimSpace(parts[1])
				met, err := strconv.Atoi(val)
				if err == nil {
					return met, nil
				}
			}
		}
	}

	return 0, fmt.Errorf("metric not found in output for interface %s", realName)
}

// BackupOriginalMetrics records current metrics so they can be restored cleanly
func (m *MetricManager) BackupOriginalMetrics(primaryName, secondaryName string) {
	m.mu.Lock()
	defer m.mu.Unlock()

	m.primaryName = primaryName
	m.secondaryName = secondaryName

	if pMet, err := m.GetInterfaceMetric(primaryName); err == nil {
		m.originalPrimaryMetric = pMet
		m.hasBackedUpPrimary = true
	}

	if sMet, err := m.GetInterfaceMetric(secondaryName); err == nil {
		m.originalSecondaryMetric = sMet
		m.hasBackedUpSecondary = true
	}
}

// SetInterfaceMetric updates an interface IPv4 metric using netsh
func (m *MetricManager) SetInterfaceMetric(name string, metric int) error {
	if runtime.GOOS != "windows" {
		return nil
	}

	realName, err := ResolveAdapterName(name)
	if err != nil {
		realName = name
	}

	// netsh interface ipv4 set interface "Ethernet" metric=10 store=active
	cmd := exec.Command("netsh", "interface", "ipv4", "set", "interface",
		fmt.Sprintf("interface=%s", realName),
		fmt.Sprintf("metric=%d", metric),
		"store=active",
	)

	out, err := cmd.CombinedOutput()
	if err != nil {
		return fmt.Errorf("netsh set metric failed for %s (%s): %w", realName, strings.TrimSpace(string(out)), err)
	}

	return nil
}

// ApplyPair sets the metrics for primary and secondary simultaneously
func (m *MetricManager) ApplyPair(primaryName string, primaryMetric int, secondaryName string, secondaryMetric int) error {
	m.mu.Lock()
	defer m.mu.Unlock()

	var errs []string

	if err := m.SetInterfaceMetric(primaryName, primaryMetric); err != nil {
		errs = append(errs, fmt.Sprintf("primary (%s): %v", primaryName, err))
	}

	if err := m.SetInterfaceMetric(secondaryName, secondaryMetric); err != nil {
		errs = append(errs, fmt.Sprintf("secondary (%s): %v", secondaryName, err))
	}

	if len(errs) > 0 {
		return fmt.Errorf("error applying metrics: %s", strings.Join(errs, "; "))
	}

	return nil
}

// Restore restores original saved metrics on shutdown
func (m *MetricManager) Restore() {
	m.mu.Lock()
	defer m.mu.Unlock()

	if m.hasBackedUpPrimary && m.primaryName != "" {
		_ = m.SetInterfaceMetric(m.primaryName, m.originalPrimaryMetric)
	}

	if m.hasBackedUpSecondary && m.secondaryName != "" {
		_ = m.SetInterfaceMetric(m.secondaryName, m.originalSecondaryMetric)
	}
}

// GetOriginalMetrics returns backed up metrics
func (m *MetricManager) GetOriginalMetrics() (primary int, hasPrimary bool, secondary int, hasSecondary bool) {
	m.mu.Lock()
	defer m.mu.Unlock()
	return m.originalPrimaryMetric, m.hasBackedUpPrimary, m.originalSecondaryMetric, m.hasBackedUpSecondary
}
