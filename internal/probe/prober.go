package probe

import (
	"context"
	"fmt"
	"net"
	"strings"
	"sync"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/routing"
)

// ProbeState represents health status
type ProbeState string

const (
	StateUnknown      ProbeState = "UNKNOWN"
	StateHealthy      ProbeState = "HEALTHY"
	StateDegraded     ProbeState = "DEGRADED"
	StateDown         ProbeState = "DOWN"
	StateDisconnected ProbeState = "DISCONNECTED"
)

// Sample is a single probe result in history
type Sample struct {
	Timestamp time.Time `json:"timestamp"`
	LatencyMs float64   `json:"latency_ms"`
	Success   bool      `json:"success"`
}

// InterfaceStats holds rolling health statistics for an adapter
type InterfaceStats struct {
	Name                 string     `json:"name"`
	ConfiguredName       string     `json:"configured_name"`
	IP                   string     `json:"ip"`
	State                ProbeState `json:"state"`
	Metric               int        `json:"metric"`
	ConsecutiveFailures  int        `json:"consecutive_failures"`
	ConsecutiveSuccesses int        `json:"consecutive_successes"`
	LatencyMs            float64    `json:"latency_ms"`
	AvgLatencyMs         float64    `json:"avg_latency_ms"`
	MinLatencyMs         float64    `json:"min_latency_ms"`
	MaxLatencyMs         float64    `json:"max_latency_ms"`
	PacketLoss           float64    `json:"packet_loss"` // 0.0 to 100.0%
	LastCheck            time.Time  `json:"last_check"`
	LastError            string     `json:"last_error"`
	History              []Sample   `json:"history"`
}

// Prober monitors health of primary and secondary interfaces
type Prober struct {
	mu           sync.RWMutex
	cfg          *config.Config
	metricMgr    *routing.MetricManager
	stats        map[string]*InterfaceStats
	maxHistory   int
	stopCh       chan struct{}
	running      bool
	onCycleDone  func(stats map[string]*InterfaceStats)
}

// NewProber initializes a Prober
func NewProber(cfg *config.Config, metricMgr *routing.MetricManager) *Prober {
	p := &Prober{
		cfg:        cfg,
		metricMgr:  metricMgr,
		stats:      make(map[string]*InterfaceStats),
		maxHistory: 30, // 30 samples window
		stopCh:     make(chan struct{}),
	}

	p.initAdapter(cfg.PrimaryAdapter)
	p.initAdapter(cfg.SecondaryAdapter)

	return p
}

func (p *Prober) initAdapter(name string) {
	p.stats[name] = &InterfaceStats{
		ConfiguredName: name,
		State:          StateUnknown,
		History:        make([]Sample, 0, p.maxHistory),
	}
}

// SetOnCycleDone registers a callback executed after each probe cycle
func (p *Prober) SetOnCycleDone(cb func(stats map[string]*InterfaceStats)) {
	p.mu.Lock()
	defer p.mu.Unlock()
	p.onCycleDone = cb
}

// Start begins background probing
func (p *Prober) Start() {
	p.mu.Lock()
	if p.running {
		p.mu.Unlock()
		return
	}
	p.running = true
	p.stopCh = make(chan struct{})
	p.mu.Unlock()

	go p.loop()
}

// Stop stops the probe background loop
func (p *Prober) Stop() {
	p.mu.Lock()
	if !p.running {
		p.mu.Unlock()
		return
	}
	p.running = false
	close(p.stopCh)
	p.mu.Unlock()
}

func (p *Prober) loop() {
	// Initial immediate check
	p.probeAll()

	interval := time.Duration(p.cfg.ProbeIntervalMs) * time.Millisecond
	if interval < 500*time.Millisecond {
		interval = 2000 * time.Millisecond
	}

	ticker := time.NewTicker(interval)
	defer ticker.Stop()

	for {
		select {
		case <-p.stopCh:
			return
		case <-ticker.C:
			p.probeAll()
		}
	}
}

// ProbeAll runs a single probe cycle for both configured interfaces
func (p *Prober) ProbeAll() {
	p.probeAll()
}

func (p *Prober) probeAll() {
	cfg := p.cfg.Clone()

	// Probe primary and secondary concurrently
	var wg sync.WaitGroup
	adapters := []string{cfg.PrimaryAdapter, cfg.SecondaryAdapter}

	for _, name := range adapters {
		wg.Add(1)
		go func(adapterName string) {
			defer wg.Done()
			p.probeAdapter(adapterName, cfg)
		}(name)
	}

	wg.Wait()

	// Notify callback if registered
	p.mu.RLock()
	cb := p.onCycleDone
	snapshot := p.cloneStatsUnlocked()
	p.mu.RUnlock()

	if cb != nil {
		cb(snapshot)
	}
}

func (p *Prober) probeAdapter(configuredName string, cfg *config.Config) {
	// 1. Resolve real adapter name on Windows
	realName, _ := routing.ResolveAdapterName(configuredName)

	// 2. Query metric
	currentMetric := 0
	if p.metricMgr != nil {
		if m, err := p.metricMgr.GetInterfaceMetric(realName); err == nil {
			currentMetric = m
		}
	}

	// 3. Find interface and assigned IPv4
	ip, err := findInterfaceIPv4(realName)
	if err != nil {
		// Try with original configuredName as fallback
		ip, err = findInterfaceIPv4(configuredName)
	}

	now := time.Now()

	p.mu.Lock()
	stat, exists := p.stats[configuredName]
	if !exists {
		stat = &InterfaceStats{
			ConfiguredName: configuredName,
			History:        make([]Sample, 0, p.maxHistory),
		}
		p.stats[configuredName] = stat
	}
	stat.Name = realName
	stat.Metric = currentMetric
	stat.LastCheck = now

	if err != nil || ip == nil {
		// Disconnected or no IP
		stat.IP = ""
		stat.State = StateDisconnected
		stat.LastError = "No active IPv4 address or cable unplugged"
		stat.ConsecutiveSuccesses = 0
		stat.ConsecutiveFailures++

		// Record failed sample
		stat.recordSample(Sample{
			Timestamp: now,
			LatencyMs: 0,
			Success:   false,
		}, p.maxHistory)

		stat.recomputeMetrics(cfg)
		p.mu.Unlock()
		return
	}

	stat.IP = ip.String()
	p.mu.Unlock()

	// 4. Dial probe targets
	timeout := time.Duration(cfg.ProbeTimeoutMs) * time.Millisecond
	if timeout <= 0 {
		timeout = 1500 * time.Millisecond
	}

	latency, probeErr := probeTargets(ip, cfg.ProbeTargets, timeout)

	p.mu.Lock()
	defer p.mu.Unlock()

	if probeErr != nil {
		stat.LastError = probeErr.Error()
		stat.ConsecutiveFailures++
		stat.ConsecutiveSuccesses = 0
		stat.recordSample(Sample{
			Timestamp: now,
			LatencyMs: 0,
			Success:   false,
		}, p.maxHistory)
	} else {
		stat.LastError = ""
		stat.LatencyMs = latency
		stat.ConsecutiveSuccesses++
		stat.ConsecutiveFailures = 0
		stat.recordSample(Sample{
			Timestamp: now,
			LatencyMs: latency,
			Success:   true,
		}, p.maxHistory)
	}

	stat.recomputeMetrics(cfg)
}

func (s *InterfaceStats) recordSample(sample Sample, maxHistory int) {
	s.History = append(s.History, sample)
	if len(s.History) > maxHistory {
		s.History = s.History[len(s.History)-maxHistory:]
	}
}

func (s *InterfaceStats) recomputeMetrics(cfg *config.Config) {
	if len(s.History) == 0 {
		s.PacketLoss = 0
		return
	}

	var sumLatency float64
	var minLatency float64 = 999999
	var maxLatency float64 = 0
	var successCount int
	var failCount int

	for _, sample := range s.History {
		if sample.Success {
			successCount++
			sumLatency += sample.LatencyMs
			if sample.LatencyMs < minLatency {
				minLatency = sample.LatencyMs
			}
			if sample.LatencyMs > maxLatency {
				maxLatency = sample.LatencyMs
			}
		} else {
			failCount++
		}
	}

	total := len(s.History)
	s.PacketLoss = (float64(failCount) / float64(total)) * 100.0

	if successCount > 0 {
		s.AvgLatencyMs = sumLatency / float64(successCount)
		s.MinLatencyMs = minLatency
		s.MaxLatencyMs = maxLatency
	} else {
		s.AvgLatencyMs = 0
		s.MinLatencyMs = 0
		s.MaxLatencyMs = 0
	}

	// Determine state
	if s.State == StateDisconnected {
		return
	}

	if s.ConsecutiveFailures >= cfg.FailoverThreshold || s.PacketLoss >= 80.0 {
		s.State = StateDown
	} else if s.PacketLoss > 20.0 || (s.AvgLatencyMs > 250.0 && successCount > 3) {
		s.State = StateDegraded
	} else if s.ConsecutiveSuccesses >= cfg.RecoveryThreshold {
		s.State = StateHealthy
	} else if s.State == StateUnknown {
		if successCount > 0 {
			s.State = StateHealthy
		} else {
			s.State = StateDown
		}
	}
}

// probeTargets probes targets in parallel and returns the fastest round-trip latency
func probeTargets(localIP net.IP, targets []string, timeout time.Duration) (float64, error) {
	if len(targets) == 0 {
		return 0, fmt.Errorf("no probe targets defined")
	}

	type result struct {
		latency float64
		err     error
	}

	resCh := make(chan result, len(targets))
	ctx, cancel := context.WithTimeout(context.Background(), timeout)
	defer cancel()

	for _, target := range targets {
		go func(dst string) {
			addr := dst
			if !strings.Contains(addr, ":") {
				addr = net.JoinHostPort(addr, "53")
			}

			start := time.Now()
			dialer := &net.Dialer{
				LocalAddr: &net.TCPAddr{
					IP: localIP,
				},
				Timeout: timeout,
			}

			conn, err := dialer.DialContext(ctx, "tcp", addr)
			if err != nil {
				resCh <- result{err: err}
				return
			}
			_ = conn.Close()
			latency := float64(time.Since(start).Microseconds()) / 1000.0 // in ms
			resCh <- result{latency: latency}
		}(target)
	}

	var bestLatency float64 = 999999
	var hasSuccess bool
	var lastErr error

	for i := 0; i < len(targets); i++ {
		res := <-resCh
		if res.err == nil {
			hasSuccess = true
			if res.latency < bestLatency {
				bestLatency = res.latency
			}
		} else {
			lastErr = res.err
		}
	}

	if hasSuccess {
		return bestLatency, nil
	}

	if lastErr != nil {
		return 0, lastErr
	}
	return 0, fmt.Errorf("all probe targets failed")
}

// findInterfaceIPv4 finds the active IPv4 address assigned to a network interface
func findInterfaceIPv4(targetName string) (net.IP, error) {
	ifaces, err := net.Interfaces()
	if err != nil {
		return nil, err
	}

	targetLower := strings.ToLower(strings.TrimSpace(targetName))

	// Find interface by exact or prefix/substring name
	var matchedIface *net.Interface
	for i := range ifaces {
		if strings.ToLower(ifaces[i].Name) == targetLower {
			matchedIface = &ifaces[i]
			break
		}
	}

	if matchedIface == nil {
		for i := range ifaces {
			if strings.HasPrefix(strings.ToLower(ifaces[i].Name), targetLower) {
				matchedIface = &ifaces[i]
				break
			}
		}
	}

	if matchedIface == nil {
		for i := range ifaces {
			if strings.Contains(strings.ToLower(ifaces[i].Name), targetLower) {
				matchedIface = &ifaces[i]
				break
			}
		}
	}

	if matchedIface == nil {
		return nil, fmt.Errorf("interface %s not found in system", targetName)
	}

	// Verify interface is up
	if matchedIface.Flags&net.FlagUp == 0 {
		return nil, fmt.Errorf("interface %s is down", matchedIface.Name)
	}

	addrs, err := matchedIface.Addrs()
	if err != nil {
		return nil, err
	}

	for _, addr := range addrs {
		var ip net.IP
		switch v := addr.(type) {
		case *net.IPNet:
			ip = v.IP
		case *net.IPAddr:
			ip = v.IP
		}

		if ip == nil || ip.IsLoopback() {
			continue
		}

		// We want IPv4
		ipv4 := ip.To4()
		if ipv4 != nil {
			return ipv4, nil
		}
	}

	return nil, fmt.Errorf("interface %s has no active IPv4 address", matchedIface.Name)
}

// GetStats returns stats for a specific adapter
func (p *Prober) GetStats(adapterName string) *InterfaceStats {
	p.mu.RLock()
	defer p.mu.RUnlock()

	stat, ok := p.stats[adapterName]
	if !ok {
		return nil
	}
	cp := *stat
	cp.History = append([]Sample(nil), stat.History...)
	return &cp
}

// GetAllStats returns a map snapshot of all interface stats
func (p *Prober) GetAllStats() map[string]*InterfaceStats {
	p.mu.RLock()
	defer p.mu.RUnlock()
	return p.cloneStatsUnlocked()
}

func (p *Prober) cloneStatsUnlocked() map[string]*InterfaceStats {
	m := make(map[string]*InterfaceStats, len(p.stats))
	for k, v := range p.stats {
		cp := *v
		cp.History = append([]Sample(nil), v.History...)
		m[k] = &cp
	}
	return m
}
