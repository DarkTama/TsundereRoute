package probe

import (
	"context"
	"fmt"
	"net"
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
	GatewayIP            string     `json:"gateway_ip"`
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
	ProbeMode            string     `json:"probe_mode"`   // "direct" | "vpn_fallback"
	VPNDetected          string     `json:"vpn_detected"` // Name of active tunnel adapter (e.g. "CloudflareWARP")
	History              []Sample   `json:"history"`
}

// Prober monitors health of primary and secondary interfaces
type Prober struct {
	mu          sync.RWMutex
	cfg         *config.Config
	metricMgr   *routing.MetricManager
	ops         ProbeOps
	stats       map[string]*InterfaceStats
	maxHistory  int
	stopCh      chan struct{}
	doneCh      chan struct{} // closed when the running loop has exited
	running     bool
	onCycleDone func(stats map[string]*InterfaceStats)
}

// NewProber initializes a Prober
func NewProber(cfg *config.Config, metricMgr *routing.MetricManager) *Prober {
	p := &Prober{
		cfg:        cfg,
		metricMgr:  metricMgr,
		ops:        &DefaultProbeOps{},
		stats:      make(map[string]*InterfaceStats),
		maxHistory: 30, // 30 samples window
		stopCh:     make(chan struct{}),
	}

	p.initAdapter(cfg.PrimaryAdapter)
	p.initAdapter(cfg.SecondaryAdapter)

	return p
}

// SetProbeOps overrides the ProbeOps implementation (for testing)
func (p *Prober) SetProbeOps(ops ProbeOps) {
	p.mu.Lock()
	defer p.mu.Unlock()
	p.ops = ops
}

func (p *Prober) initAdapter(name string) {
	if name == "" { // no primary adapter
		return
	}
	p.stats[name] = &InterfaceStats{
		ConfiguredName: name,
		State:          StateUnknown,
		ProbeMode:      "direct",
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
	stopCh := make(chan struct{})
	doneCh := make(chan struct{})
	p.stopCh = stopCh
	p.doneCh = doneCh
	p.mu.Unlock()

	go func() {
		defer close(doneCh)
		p.loop(stopCh)
	}()
}

// stopWaitTimeout bounds how long Stop waits for an in-flight probe cycle.
const stopWaitTimeout = 5 * time.Second

// Stop stops the probe background loop
func (p *Prober) Stop() {
	p.mu.Lock()
	if !p.running {
		p.mu.Unlock()
		return
	}
	p.running = false
	close(p.stopCh)
	doneCh := p.doneCh
	p.mu.Unlock()

	// Wait for the loop (and any in-flight cycle with its callback) so nothing
	// runs after Stop returns. Bounded so shutdown can never hang; a cycle that
	// outlives the wait still skips its callback because stopCh is closed.
	if doneCh != nil {
		select {
		case <-doneCh:
		case <-time.After(stopWaitTimeout):
		}
	}
}

func (p *Prober) loop(stopCh <-chan struct{}) {
	p.probeCycle(stopCh)

	cfg := p.cfg.Clone()
	interval := time.Duration(cfg.ProbeIntervalMs) * time.Millisecond
	if interval < 500*time.Millisecond {
		interval = 2000 * time.Millisecond
	}

	ticker := time.NewTicker(interval)
	defer ticker.Stop()

	for {
		select {
		case <-stopCh:
			return
		case <-ticker.C:
			// Check updated interval safely
			curCfg := p.cfg.Clone()
			newInterval := time.Duration(curCfg.ProbeIntervalMs) * time.Millisecond
			if newInterval >= 500*time.Millisecond && newInterval != interval {
				interval = newInterval
				ticker.Reset(interval)
			}
			p.probeCycle(stopCh)
		}
	}
}

// ProbeAll runs a single probe cycle for both configured interfaces
func (p *Prober) ProbeAll() {
	p.probeAll()
}

func (p *Prober) probeAll() {
	p.probeCycle(nil)
}

// probeCycle runs one cycle. With a non-nil stopCh that has been closed by the
// time probing finishes, the cycle's result is dropped instead of reported.
func (p *Prober) probeCycle(stopCh <-chan struct{}) {
	cfg := p.cfg.Clone()

	var wg sync.WaitGroup
	adapters := []string{cfg.PrimaryAdapter, cfg.SecondaryAdapter}

	for _, name := range adapters {
		if name == "" {
			continue
		}
		wg.Add(1)
		go func(adapterName string) {
			defer wg.Done()
			p.probeAdapter(adapterName, cfg)
		}(name)
	}

	wg.Wait()

	if stopCh != nil {
		select {
		case <-stopCh:
			return
		default:
		}
	}

	p.mu.RLock()
	cb := p.onCycleDone
	snapshot := p.cloneStatsUnlocked()
	p.mu.RUnlock()

	if cb != nil {
		cb(snapshot)
	}
}

func (p *Prober) probeAdapter(configuredName string, cfg *config.Config) {
	p.mu.RLock()
	ops := p.ops
	p.mu.RUnlock()

	now := time.Now()
	timeout := time.Duration(cfg.ProbeTimeoutMs) * time.Millisecond
	if timeout <= 0 {
		timeout = 1500 * time.Millisecond
	}

	// Layered Health Check:
	// a. Link: adapter oper-status Up + has IPv4 + has default gateway
	detail, err := ops.GetAdapterDetail(configuredName)

	p.mu.Lock()
	stat, exists := p.stats[configuredName]
	if !exists {
		stat = &InterfaceStats{
			ConfiguredName: configuredName,
			ProbeMode:      "direct",
			History:        make([]Sample, 0, p.maxHistory),
		}
		p.stats[configuredName] = stat
	}
	stat.LastCheck = now

	// If adapter not found or not connected or no IPv4 or no gateway
	if err != nil || detail == nil || detail.OperStatus != 1 || detail.IPv4 == nil || detail.GatewayIPv4 == nil {
		stat.State = StateDisconnected
		if detail != nil {
			stat.Name = detail.Name
			stat.Metric = detail.Metric
			if detail.IPv4 != nil {
				stat.IP = detail.IPv4.String()
			} else {
				stat.IP = ""
			}
			if detail.GatewayIPv4 != nil {
				stat.GatewayIP = detail.GatewayIPv4.String()
			} else {
				stat.GatewayIP = ""
			}
		} else {
			stat.IP = ""
			stat.GatewayIP = ""
		}
		stat.LastError = "No active IPv4 address, cable unplugged, or no default gateway"
		stat.ProbeMode = "direct"
		stat.VPNDetected = ""
		stat.ConsecutiveSuccesses = 0
		stat.ConsecutiveFailures++
		stat.recordSample(Sample{Timestamp: now, LatencyMs: 0, Success: false}, p.maxHistory)
		stat.recomputeMetrics(cfg)
		p.mu.Unlock()
		return
	}

	stat.Name = detail.Name
	stat.IP = detail.IPv4.String()
	stat.GatewayIP = detail.GatewayIPv4.String()
	stat.Metric = detail.Metric
	p.mu.Unlock()

	// b. Gateway: ICMP echo to default gateway, sourced from adapter IP
	gwLatency, gwErr := ops.PingGateway(detail.IPv4, detail.GatewayIPv4, timeout)
	if gwErr != nil {
		p.mu.Lock()
		stat.LastError = fmt.Sprintf("Default gateway (%s) unreachable: %v", detail.GatewayIPv4, gwErr)
		stat.ProbeMode = "direct"
		stat.VPNDetected = ""
		stat.ConsecutiveSuccesses = 0
		stat.ConsecutiveFailures++
		stat.recordSample(Sample{Timestamp: now, LatencyMs: 0, Success: false}, p.maxHistory)
		stat.recomputeMetrics(cfg)
		p.mu.Unlock()
		return
	}

	// c. Internet: bound TCP probe
	latency, probeErr := p.probeTargets(detail.IPv4, cfg.ProbeTargets, timeout)

	p.mu.Lock()
	defer p.mu.Unlock()

	if probeErr == nil {
		// Normal internet healthy
		stat.State = StateHealthy
		stat.ProbeMode = "direct"
		stat.VPNDetected = ""
		stat.LastError = ""
		stat.LatencyMs = latency
		stat.ConsecutiveSuccesses++
		stat.ConsecutiveFailures = 0
		stat.recordSample(Sample{Timestamp: now, LatencyMs: latency, Success: true}, p.maxHistory)
		stat.recomputeMetrics(cfg)

	} else if isAcc, isUnreach := IsWSAEACCES(probeErr), IsWSAENETUNREACH(probeErr) || IsWSAEHOSTUNREACH(probeErr); isAcc || isUnreach {
		vpnName, vpnIfIndex := detectVPNForProbe(ops, detail.IfIndex, cfg.ProbeTargets)
		if isAcc && vpnName == "" {
			vpnName = "CloudflareWARP"
		}

		if vpnName == "" {
			// 10051 with no active VPN adapter: genuine unreachable network.
			stat.recordDirectFailure(cfg, now, probeErr.Error(), p.maxHistory)
			return
		}

		ncsiOK, _ := ops.CheckNCSI(detail.IfIndex)
		if !ncsiOK && vpnIfIndex != 0 && vpnIfIndex != detail.IfIndex {
			// ponytail: with two physical links under one full-tunnel VPN, tunnel NCSI
			// cannot tell which underlay carries traffic; the per-adapter gateway ping
			// above is the only per-link signal.
			if vpnNCSI, ncsiErr := ops.CheckNCSI(vpnIfIndex); ncsiErr == nil && vpnNCSI {
				ncsiOK = true
			}
		}

		if ncsiOK {
			// Gateway ok + tunnel-blocked + NCSI Internet -> HEALTHY
			stat.State = StateHealthy
			stat.ProbeMode = "vpn_fallback"
			stat.VPNDetected = vpnName
			stat.LastError = fmt.Sprintf("Internet probe blocked by VPN tunnel (%s); using gateway + Windows NCSI", vpnName)
			stat.LatencyMs = gwLatency
			stat.ConsecutiveSuccesses++
			stat.ConsecutiveFailures = 0
			stat.recordSample(Sample{Timestamp: now, LatencyMs: gwLatency, Success: true}, p.maxHistory)
			stat.recomputeMetrics(cfg)
			stat.State = StateHealthy
		} else {
			stat.ProbeMode = "vpn_fallback"
			stat.VPNDetected = vpnName
			stat.LastError = fmt.Sprintf("Internet probe blocked by VPN tunnel (%s) and Windows NCSI reports no internet", vpnName)
			stat.ConsecutiveSuccesses = 0
			stat.ConsecutiveFailures++
			stat.recordSample(Sample{Timestamp: now, LatencyMs: 0, Success: false}, p.maxHistory)
			stat.recomputeMetrics(cfg)
		}

	} else {
		// Normal internet failure (timeout, network unreachable, etc.)
		stat.recordDirectFailure(cfg, now, probeErr.Error(), p.maxHistory)
	}
}

func (s *InterfaceStats) recordDirectFailure(cfg *config.Config, now time.Time, errMsg string, maxHistory int) {
	s.ProbeMode = "direct"
	s.VPNDetected = ""
	s.LastError = errMsg
	s.ConsecutiveSuccesses = 0
	s.ConsecutiveFailures++
	s.recordSample(Sample{Timestamp: now, LatencyMs: 0, Success: false}, maxHistory)
	s.recomputeMetrics(cfg)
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

func (p *Prober) probeTargets(localIP net.IP, targets []string, timeout time.Duration) (float64, error) {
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

	p.mu.RLock()
	ops := p.ops
	p.mu.RUnlock()

	for _, target := range targets {
		go func(dst string) {
			lat, err := ops.DialTarget(ctx, localIP, dst, timeout)
			resCh <- result{latency: lat, err: err}
		}(target)
	}

	var bestLatency float64 = 999999
	var hasSuccess bool
	var lastErr error
	var vpnErr error

	for i := 0; i < len(targets); i++ {
		res := <-resCh
		if res.err == nil {
			hasSuccess = true
			if res.latency < bestLatency {
				bestLatency = res.latency
			}
		} else {
			lastErr = res.err
			if IsWSAEACCES(res.err) || (vpnErr == nil && IsVPNBlockedError(res.err)) {
				vpnErr = res.err
			}
		}
	}

	if hasSuccess {
		return bestLatency, nil
	}

	if vpnErr != nil {
		return 0, vpnErr
	}
	if lastErr != nil {
		return 0, lastErr
	}
	return 0, fmt.Errorf("all probe targets failed")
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
