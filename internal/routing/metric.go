package routing

import (
	"bufio"
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"log"
	"os"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/sysexec"
)

// InterfaceInfo contains details about a network interface
type InterfaceInfo struct {
	Index  int    `json:"index"`
	Metric int    `json:"metric"`
	MTU    int    `json:"mtu"`
	State  string `json:"state"` // "connected" or "disconnected"
	Name   string `json:"name"`
}

// SavedMetric records state needed to restore an adapter's metric
type SavedMetric struct {
	AdapterName        string `json:"adapter_name"`
	IfIndex            uint32 `json:"if_index"`
	OriginalMetric     int    `json:"original_metric"`
	UseAutomaticMetric bool   `json:"use_automatic_metric"`
}

// MetricBackupFile represents the on-disk state file for crash recovery
type MetricBackupFile struct {
	Timestamp time.Time    `json:"timestamp"`
	Primary   *SavedMetric `json:"primary,omitempty"`
	Secondary *SavedMetric `json:"secondary,omitempty"`
}

// MetricManager manages Windows IPv4 interface metrics
type MetricManager struct {
	mu sync.Mutex

	primaryName   string
	secondaryName string

	primarySaved   *SavedMetric
	secondarySaved *SavedMetric

	backupFilePath string

	// restoreOverride replaces the real metric restore. Tests set it so they never touch real adapters.
	restoreOverride func(*SavedMetric) error
	// setOverride replaces the real metric change, for the same reason.
	setOverride func(name string, metric int) error
}

// SetMetricHook replaces the real metric change (useful for testing)
func (m *MetricManager) SetMetricHook(fn func(name string, metric int) error) {
	m.mu.Lock()
	defer m.mu.Unlock()
	m.setOverride = fn
}

// NewMetricManager creates a new MetricManager
func NewMetricManager(primaryName, secondaryName string) *MetricManager {
	mgr := &MetricManager{
		primaryName:    primaryName,
		secondaryName:  secondaryName,
		backupFilePath: getMetricBackupPath(),
	}

	// Attempt to recover from a previous crash/abrupt exit if stale backup exists
	mgr.RestoreStaleBackup()

	return mgr
}

func getMetricBackupPath() string {
	if runtime.GOOS != "windows" {
		return filepath.Join(os.TempDir(), "TsundereRoute", "metric-backup.json")
	}

	programData := os.Getenv("ProgramData")
	if programData == "" {
		programData = `C:\ProgramData`
	}
	return filepath.Join(programData, "TsundereRoute", "metric-backup.json")
}

// SetBackupFilePath overrides the backup file path (useful for testing)
func (m *MetricManager) SetBackupFilePath(path string) {
	m.mu.Lock()
	defer m.mu.Unlock()
	m.backupFilePath = path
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

// GetAllInterfaces queries all IPv4 interfaces using native Win32 first, netsh fallback
func GetAllInterfaces() ([]InterfaceInfo, error) {
	if runtime.GOOS != "windows" {
		return []InterfaceInfo{
			{Index: 1, Metric: 10, State: "connected", Name: "Ethernet"},
			{Index: 2, Metric: 50, State: "connected", Name: "Wi-Fi"},
		}, nil
	}

	adapters, err := GetAdaptersAddressesNative()
	if err == nil && len(adapters) > 0 {
		var results []InterfaceInfo
		for _, a := range adapters {
			state := "disconnected"
			if a.OperStatus == 1 { // windows.IfOperStatusUp
				state = "connected"
			}
			results = append(results, InterfaceInfo{
				Index:  int(a.IfIndex),
				Metric: a.Metric,
				MTU:    1500,
				State:  state,
				Name:   a.Name,
			})
		}
		return results, nil
	}

	return getAllInterfacesNetsh()
}

func getAllInterfacesNetsh() ([]InterfaceInfo, error) {
	cmd := sysexec.Command("netsh", "interface", "ipv4", "show", "interfaces")
	out, err := cmd.Output()
	if err != nil {
		return nil, fmt.Errorf("failed to query interfaces via netsh: %w", err)
	}

	var results []InterfaceInfo
	scanner := bufio.NewScanner(bytes.NewReader(out))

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

// GetInterfaceMetric queries the current metric of a specific interface
func (m *MetricManager) GetInterfaceMetric(name string) (int, error) {
	if runtime.GOOS != "windows" {
		return 20, nil
	}

	detail, err := ResolveAdapterDetail(name)
	if err == nil {
		return detail.Metric, nil
	}

	return m.getInterfaceMetricNetsh(name)
}

func (m *MetricManager) getInterfaceMetricNetsh(name string) (int, error) {
	realName, err := ResolveAdapterName(name)
	if err != nil {
		realName = name
	}

	cmd := sysexec.Command("netsh", "interface", "ipv4", "show", "interface", realName)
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

	return 0, fmt.Errorf("metric not found in netsh output for interface %s", realName)
}

// BackupOriginalMetrics records current metrics and UseAutomaticMetric flag,
// persisting them to a state file on disk in case of sudden exit.
func (m *MetricManager) BackupOriginalMetrics(primaryName, secondaryName string) {
	m.mu.Lock()
	defer m.mu.Unlock()

	m.primaryName = primaryName
	m.secondaryName = secondaryName
	// A missing adapter must not keep the previous one's saved metric.
	m.primarySaved, m.secondarySaved = nil, nil

	if pDetail, err := ResolveAdapterDetail(primaryName); err == nil {
		m.primarySaved = &SavedMetric{
			AdapterName:        pDetail.Name,
			IfIndex:            pDetail.IfIndex,
			OriginalMetric:     pDetail.Metric,
			UseAutomaticMetric: pDetail.UseAutomaticMetric,
		}
	}

	if sDetail, err := ResolveAdapterDetail(secondaryName); err == nil {
		m.secondarySaved = &SavedMetric{
			AdapterName:        sDetail.Name,
			IfIndex:            sDetail.IfIndex,
			OriginalMetric:     sDetail.Metric,
			UseAutomaticMetric: sDetail.UseAutomaticMetric,
		}
	}

	m.persistBackupLocked()
}

func (m *MetricManager) persistBackupLocked() {
	if m.backupFilePath == "" {
		return
	}

	if m.primarySaved == nil && m.secondarySaved == nil {
		return
	}

	data, err := json.MarshalIndent(MetricBackupFile{
		Timestamp: time.Now(),
		Primary:   m.primarySaved,
		Secondary: m.secondarySaved,
	}, "", "  ")
	if err != nil {
		return
	}

	dir := filepath.Dir(m.backupFilePath)
	_ = os.MkdirAll(dir, 0755)
	_ = os.WriteFile(m.backupFilePath, data, 0600)
}

// RestoreStaleBackup checks for a leftover backup file from a crash and restores it
func (m *MetricManager) RestoreStaleBackup() {
	m.mu.Lock()
	defer m.mu.Unlock()

	if m.backupFilePath == "" {
		return
	}

	data, err := os.ReadFile(m.backupFilePath)
	if err != nil {
		return // File does not exist or cannot be read
	}

	var bf MetricBackupFile
	if err := json.Unmarshal(data, &bf); err != nil {
		_ = os.Remove(m.backupFilePath)
		return
	}

	log.Printf("[TsundereRoute] Found stale metric backup from %v. Restoring original metrics...", bf.Timestamp)

	if IsElevated() {
		if bf.Primary != nil {
			_ = m.restoreAdapterMetric(bf.Primary)
		}
		if bf.Secondary != nil {
			_ = m.restoreAdapterMetric(bf.Secondary)
		}
	}

	_ = os.Remove(m.backupFilePath)
}

func (m *MetricManager) restoreAdapterMetric(saved *SavedMetric) error {
	if saved == nil {
		return nil
	}

	if m.restoreOverride != nil {
		return m.restoreOverride(saved)
	}

	if runtime.GOOS != "windows" {
		return nil
	}

	if saved.IfIndex > 0 {
		err := setIpInterfaceMetricNative(saved.IfIndex, saved.OriginalMetric, saved.UseAutomaticMetric)
		if err == nil {
			return nil
		}
	}

	// Fallback using adapter name
	detail, err := ResolveAdapterDetail(saved.AdapterName)
	if errors.Is(err, ErrAdapterNotFound) {
		return nil // adapter is gone (e.g. unplugged dongle): nothing to restore
	}
	if err == nil {
		errNative := setIpInterfaceMetricNative(detail.IfIndex, saved.OriginalMetric, saved.UseAutomaticMetric)
		if errNative == nil {
			return nil
		}
	}

	// Fallback using netsh
	if saved.UseAutomaticMetric {
		cmd := sysexec.Command("netsh", "interface", "ipv4", "set", "interface",
			fmt.Sprintf("interface=%s", saved.AdapterName),
			"metric=default",
			"store=active",
		)
		return cmd.Run()
	}

	return m.setInterfaceMetricNetsh(saved.AdapterName, saved.OriginalMetric)
}

// SetInterfaceMetric updates an interface IPv4 metric (disabling automatic metric).
// An empty or non-existent adapter is skipped without an error.
func (m *MetricManager) SetInterfaceMetric(name string, metric int) error {
	detail, err := ResolveAdapterDetail(name)
	if errors.Is(err, ErrAdapterNotFound) {
		return nil
	}

	if m.setOverride != nil {
		return m.setOverride(name, metric)
	}

	if runtime.GOOS != "windows" {
		return nil
	}

	if err == nil {
		errNative := setIpInterfaceMetricNative(detail.IfIndex, metric, false)
		if errNative == nil {
			return nil
		}
	}

	return m.setInterfaceMetricNetsh(name, metric)
}

func (m *MetricManager) setInterfaceMetricNetsh(name string, metric int) error {
	realName, err := ResolveAdapterName(name)
	if err != nil {
		realName = name
	}

	cmd := sysexec.Command("netsh", "interface", "ipv4", "set", "interface",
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

// Restore restores original saved metrics and automatic metric flags on shutdown
func (m *MetricManager) Restore() {
	m.mu.Lock()
	defer m.mu.Unlock()

	if IsElevated() {
		if m.primarySaved != nil {
			if err := m.restoreAdapterMetric(m.primarySaved); err != nil {
				log.Printf("[TsundereRoute] Error restoring primary metric: %v", err)
			}
		}

		if m.secondarySaved != nil {
			if err := m.restoreAdapterMetric(m.secondarySaved); err != nil {
				log.Printf("[TsundereRoute] Error restoring secondary metric: %v", err)
			}
		}
	}

	if m.backupFilePath != "" {
		_ = os.Remove(m.backupFilePath)
	}
}

// GetOriginalMetrics returns backed up metrics
func (m *MetricManager) GetOriginalMetrics() (primary int, hasPrimary bool, secondary int, hasSecondary bool) {
	m.mu.Lock()
	defer m.mu.Unlock()

	if m.primarySaved != nil {
		primary = m.primarySaved.OriginalMetric
		hasPrimary = true
	}
	if m.secondarySaved != nil {
		secondary = m.secondarySaved.OriginalMetric
		hasSecondary = true
	}

	return primary, hasPrimary, secondary, hasSecondary
}
