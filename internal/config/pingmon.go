package config

import (
	"fmt"
	"strings"
)

// GatewayKeyword is the special pingmon target that resolves to the primary
// adapter's current default gateway.
const GatewayKeyword = "gateway"

// Log modes for pingmon.
const (
	LogOff      = "off"
	LogFailures = "failures"
	LogAll      = "all"
)

// PingPreset is a named list of ping targets (hostnames or IPs).
type PingPreset struct {
	Name    string   `json:"name"`
	Targets []string `json:"targets"`
}

// PingMonConfig configures the Ping Tracer style latency monitor. It is
// monitoring-only and never influences failover decisions.
type PingMonConfig struct {
	// Autostart begins pinging when the daemon starts.
	Autostart bool `json:"autostart"`
	// IntervalMs is the delay between pings per target (100..60000).
	IntervalMs int `json:"interval_ms"`
	// TimeoutMs is the per-ping timeout.
	TimeoutMs int `json:"timeout_ms"`
	// Source is "auto" (OS routing) or an adapter name to bind the IPv4 of.
	Source string `json:"source"`
	// RetentionMin is how many minutes of samples are kept in memory per target.
	RetentionMin int `json:"retention_min"`
	// StatsWindowSec is the rolling window used for loss/avg/min/max/jitter.
	StatsWindowSec int `json:"stats_window_sec"`
	// LogMode is off | failures | all.
	LogMode string `json:"log_mode"`
	// LogDir overrides the CSV log directory (empty = %ProgramData%\TsundereRoute\logs).
	// The Windows service ignores it: it must not write to user-chosen folders.
	LogDir string `json:"log_dir"`
	// HighPingMs is the latency (ms) above which the widget and Ping Tracer mark a sample as high.
	HighPingMs int `json:"high_ping_ms"`
	// LogRetentionDays deletes daily CSV files older than this.
	LogRetentionDays int `json:"log_retention_days"`
	// LogMaxMB caps the total size of all log files.
	LogMaxMB int `json:"log_max_mb"`
	// ActivePreset names the preset in Presets that is currently monitored.
	ActivePreset string `json:"active_preset"`
	// Presets are named target lists.
	Presets []PingPreset `json:"presets"`
}

// DefaultPingMon returns the default monitor configuration.
func DefaultPingMon() PingMonConfig {
	return PingMonConfig{
		Autostart:        true,
		IntervalMs:       1000,
		TimeoutMs:        1000,
		Source:           "auto",
		RetentionMin:     60,
		StatsWindowSec:   300,
		LogMode:          LogFailures,
		HighPingMs:       DefaultHighPingMs,
		LogRetentionDays: 14,
		LogMaxMB:         200,
		ActivePreset:     "Default",
		Presets: []PingPreset{{
			Name:    "Default",
			Targets: []string{GatewayKeyword, "1.1.1.1", "8.8.8.8", "google.com", "youtube.com"},
		}},
	}
}

// Clone deep-copies the config.
func (p PingMonConfig) Clone() PingMonConfig {
	out := p
	out.Presets = make([]PingPreset, len(p.Presets))
	for i, ps := range p.Presets {
		out.Presets[i] = PingPreset{Name: ps.Name, Targets: cloneStrings(ps.Targets)}
	}
	return out
}

// Normalize replaces nil slices with empty slices so JSON serialization never emits null.
func (p *PingMonConfig) Normalize() {
	if p.Presets == nil {
		p.Presets = []PingPreset{}
		return
	}
	for i := range p.Presets {
		if p.Presets[i].Targets == nil {
			p.Presets[i].Targets = []string{}
		}
	}
}

// ActiveTargets returns the targets of the active preset (nil if missing).
func (p PingMonConfig) ActiveTargets() []string {
	for _, ps := range p.Presets {
		if ps.Name == p.ActivePreset {
			return append([]string(nil), ps.Targets...)
		}
	}
	return nil
}

const (
	maxPresets          = 50
	maxTargetsPerPreset = 30
)

// DefaultHighPingMs is the default pingmon.high_ping_ms threshold.
const DefaultHighPingMs = 100

// Bounds for pingmon.high_ping_ms.
const (
	MinHighPingMs = 20
	MaxHighPingMs = 2000
)

// Validate checks the pingmon section.
func (p PingMonConfig) Validate() error {
	if p.IntervalMs < 100 || p.IntervalMs > 60000 {
		return fmt.Errorf("pingmon.interval_ms must be 100..60000")
	}
	if p.TimeoutMs < 100 || p.TimeoutMs > 30000 {
		return fmt.Errorf("pingmon.timeout_ms must be 100..30000")
	}
	if strings.TrimSpace(p.Source) == "" {
		return fmt.Errorf("pingmon.source cannot be empty (use \"auto\")")
	}
	if p.HighPingMs < MinHighPingMs || p.HighPingMs > MaxHighPingMs {
		return fmt.Errorf("pingmon.high_ping_ms must be %d..%d", MinHighPingMs, MaxHighPingMs)
	}
	if p.RetentionMin < 1 || p.RetentionMin > 1440 {
		return fmt.Errorf("pingmon.retention_min must be 1..1440")
	}
	if p.StatsWindowSec < 10 || p.StatsWindowSec > 86400 {
		return fmt.Errorf("pingmon.stats_window_sec must be 10..86400")
	}
	switch p.LogMode {
	case LogOff, LogFailures, LogAll:
	default:
		return fmt.Errorf("pingmon.log_mode must be off, failures or all")
	}
	if p.LogRetentionDays < 1 || p.LogRetentionDays > 3650 {
		return fmt.Errorf("pingmon.log_retention_days must be 1..3650")
	}
	if p.LogMaxMB < 1 || p.LogMaxMB > 100000 {
		return fmt.Errorf("pingmon.log_max_mb must be 1..100000")
	}
	if len(p.Presets) == 0 || len(p.Presets) > maxPresets {
		return fmt.Errorf("pingmon.presets must contain 1..%d presets", maxPresets)
	}
	seen := map[string]bool{}
	found := false
	for _, ps := range p.Presets {
		n := strings.TrimSpace(ps.Name)
		if n == "" || n != ps.Name || len(n) > 64 {
			return fmt.Errorf("pingmon preset names must be non-empty, trimmed, <=64 chars")
		}
		if seen[n] {
			return fmt.Errorf("duplicate pingmon preset %q", n)
		}
		seen[n] = true
		if n == p.ActivePreset {
			found = true
		}
		if len(ps.Targets) > maxTargetsPerPreset {
			return fmt.Errorf("preset %q has more than %d targets", n, maxTargetsPerPreset)
		}
		tseen := map[string]bool{}
		for _, t := range ps.Targets {
			if err := ValidateTarget(t); err != nil {
				return fmt.Errorf("preset %q: %w", n, err)
			}
			if tseen[t] {
				return fmt.Errorf("preset %q: duplicate target %q", n, t)
			}
			tseen[t] = true
		}
	}
	if !found {
		return fmt.Errorf("pingmon.active_preset %q not found in presets", p.ActivePreset)
	}
	return nil
}

// ValidateTarget checks a single hostname / IP / "gateway" target string.
func ValidateTarget(t string) error {
	if t == "" || len(t) > 253 {
		return fmt.Errorf("invalid target %q", t)
	}
	for _, r := range t {
		if r <= ' ' || r == '/' || r == '\\' || r == '"' || r == '<' || r == '>' || r == 0x7f {
			return fmt.Errorf("invalid character in target %q", t)
		}
	}
	return nil
}

// PingMonSnapshot returns a deep copy of the pingmon section.
func (c *Config) PingMonSnapshot() PingMonConfig {
	c.mu.RLock()
	defer c.mu.RUnlock()
	return c.PingMon.Clone()
}

// SetPingMon validates and replaces the pingmon section.
func (c *Config) SetPingMon(p PingMonConfig) error {
	p.Normalize()
	if err := p.Validate(); err != nil {
		return err
	}
	c.mu.Lock()
	c.PingMon = p.Clone()
	c.mu.Unlock()
	return nil
}

// SavePreset adds or updates a preset in PingMonConfig with the given name and targets.
// It also sets ActivePreset to name.
func (p *PingMonConfig) SavePreset(name string, targets []string) error {
	name = strings.TrimSpace(name)
	if name == "" || len(name) > 64 {
		return fmt.Errorf("preset name must be non-empty and <= 64 characters")
	}
	if len(targets) == 0 {
		return fmt.Errorf("preset must contain at least one target")
	}
	if len(targets) > maxTargetsPerPreset {
		return fmt.Errorf("preset cannot have more than %d targets", maxTargetsPerPreset)
	}
	tseen := map[string]bool{}
	for _, t := range targets {
		if err := ValidateTarget(t); err != nil {
			return fmt.Errorf("preset %q: %w", name, err)
		}
		if tseen[t] {
			return fmt.Errorf("preset %q: duplicate target %q", name, t)
		}
		tseen[t] = true
	}

	found := false
	for i, ps := range p.Presets {
		if strings.EqualFold(ps.Name, name) {
			p.Presets[i].Name = name
			p.Presets[i].Targets = cloneStrings(targets)
			found = true
			break
		}
	}
	if !found {
		if len(p.Presets) >= maxPresets {
			return fmt.Errorf("maximum number of presets reached (%d)", maxPresets)
		}
		p.Presets = append(p.Presets, PingPreset{
			Name:    name,
			Targets: cloneStrings(targets),
		})
	}
	p.ActivePreset = name
	return nil
}

// DeletePreset removes a preset by name. Cannot delete "Default".
func (p *PingMonConfig) DeletePreset(name string) error {
	name = strings.TrimSpace(name)
	if strings.EqualFold(name, "Default") {
		return fmt.Errorf("cannot delete Default preset")
	}
	idx := -1
	for i, ps := range p.Presets {
		if strings.EqualFold(ps.Name, name) {
			idx = i
			break
		}
	}
	if idx == -1 {
		return fmt.Errorf("preset %q not found", name)
	}

	p.Presets = append(p.Presets[:idx], p.Presets[idx+1:]...)
	if strings.EqualFold(p.ActivePreset, name) {
		p.ActivePreset = "Default"
	}
	return nil
}
