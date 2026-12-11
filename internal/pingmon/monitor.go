package pingmon

import (
	"context"
	"errors"
	"net"
	"reflect"
	"sort"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/icmp"
)

// Deps are the OS-facing collaborators; tests replace them with fakes.
type Deps struct {
	Pinger icmp.Pinger
	// LookupIPv4 resolves a hostname to IPv4 addresses.
	LookupIPv4 func(ctx context.Context, host string) ([]net.IP, error)
	// SourceIP returns the IPv4 of the named adapter.
	SourceIP func(adapter string) (net.IP, error)
	// Gateway returns the primary adapter's current default gateway.
	Gateway func() (net.IP, error)
	// Adapters lists adapter names that have an IPv4 address (for the UI).
	Adapters func() []string
	// IsBlocked reports whether err means a VPN/firewall denied a bound send.
	IsBlocked func(err error) bool
	// NewLog builds the CSV log writer (default NewLogWriter).
	NewLog func(LogOptions) *LogWriter
	// WifiSignal returns the connected Wi-Fi signal quality (0-100) and whether
	// a Wi-Fi connection is active.
	WifiSignal func() (percent int, connected bool, err error)
	// VPN returns the currently active VPN adapter name, or "" if none.
	VPN func() string
	Now func() time.Time
}

const (
	maxRingSamples   = 100000
	gatewayRefresh   = 10 * time.Second
	hostRefresh      = 5 * time.Minute
	unresolvedRetry  = 5 * time.Second
	sourceIPRefresh  = 5 * time.Second
	resolveTimeout   = 4 * time.Second
	heavyRateWarnMs     = 500
	minWifiSamplePeriod = time.Second
	pingPayloadLabel    = "auto"
)

type target struct {
	id   string // == configured target string
	mon  *Monitor
	host string // hostname/IP/"gateway"

	mu        sync.RWMutex
	ip        net.IP
	resolveE  string
	ring      *Ring
	okTotal   uint64
	failTotal uint64
	lastCode  uint32
	lastStat  SampleStatus
	blocked   bool

	forceResolve atomic.Bool
}

// Monitor owns the per-target ping sessions.
type Monitor struct {
	deps Deps

	opMu    sync.Mutex // serialises Start/Stop/Apply
	mu      sync.RWMutex
	cfg     config.PingMonConfig
	targets []*target
	running bool
	cancel  context.CancelFunc
	wg      sync.WaitGroup
	gen     atomic.Int64
	logw    *LogWriter
	started time.Time

	sigMu            sync.Mutex
	lastWifiSampleAt time.Time
	lastWifiPct      uint8
	lastWifiOK       bool
	lastVPNSampleAt  time.Time
	lastVPNName      string
}

// New creates an idle Monitor.
func New(d Deps) *Monitor {
	if d.Now == nil {
		d.Now = time.Now
	}
	if d.NewLog == nil {
		d.NewLog = NewLogWriter
	}
	if d.IsBlocked == nil {
		d.IsBlocked = func(error) bool { return false }
	}
	if d.LookupIPv4 == nil {
		d.LookupIPv4 = func(ctx context.Context, host string) ([]net.IP, error) { return nil, errors.New("no resolver") }
	}
	return &Monitor{deps: d, cfg: config.DefaultPingMon()}
}

// Gen is bumped whenever the target set / running state changes so clients
// know to refetch /status.
func (m *Monitor) Gen() int64 { return m.gen.Load() }

// Running reports whether sessions are active.
func (m *Monitor) Running() bool {
	m.mu.RLock()
	defer m.mu.RUnlock()
	return m.running
}

// Config returns a copy of the current config.
func (m *Monitor) Config() config.PingMonConfig {
	m.mu.RLock()
	defer m.mu.RUnlock()
	return m.cfg.Clone()
}

func sessionKey(c config.PingMonConfig) any {
	return struct {
		T        []string
		I, To, R int
		Src      string
	}{c.ActiveTargets(), c.IntervalMs, c.TimeoutMs, c.RetentionMin, c.Source}
}

// Apply installs a new config. Sessions restart only if something affecting
// them changed (targets, interval, timeout, source, retention); log settings
// are applied live.
func (m *Monitor) Apply(c config.PingMonConfig) {
	m.opMu.Lock()
	defer m.opMu.Unlock()

	m.mu.Lock()
	old := m.cfg
	m.cfg = c.Clone()
	running := m.running
	m.mu.Unlock()

	m.applyLog(c)

	if running && !reflect.DeepEqual(sessionKey(old), sessionKey(c)) {
		m.stopLocked()
		m.startLocked()
	}
	m.gen.Add(1)
}

func (m *Monitor) applyLog(c config.PingMonConfig) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if c.LogMode == config.LogOff {
		if m.logw != nil {
			m.logw.SetMode(config.LogOff)
		}
		return
	}
	want := strings.TrimSpace(c.LogDir)
	if m.logw != nil && m.logw.requested != want {
		m.logw.Close()
		m.logw = nil
	}
	if m.logw == nil {
		m.logw = m.deps.NewLog(LogOptions{Dir: c.LogDir, Mode: c.LogMode,
			RetentionDays: c.LogRetentionDays, MaxBytes: int64(c.LogMaxMB) << 20, Now: m.deps.Now})
		m.logw.requested = want
	}
	m.logw.SetMode(c.LogMode)
	m.logw.SetRetention(c.LogRetentionDays, int64(c.LogMaxMB)<<20)
}

// Start begins pinging the active preset. No-op if already running.
func (m *Monitor) Start() {
	m.opMu.Lock()
	defer m.opMu.Unlock()
	m.startLocked()
	m.gen.Add(1)
}

// Stop halts all sessions (history is kept for display until next Start).
func (m *Monitor) Stop() {
	m.opMu.Lock()
	defer m.opMu.Unlock()
	m.stopLocked()
	m.gen.Add(1)
}

// Close stops the monitor and flushes the log.
func (m *Monitor) Close() {
	m.Stop()
	m.mu.Lock()
	lw := m.logw
	m.logw = nil
	m.mu.Unlock()
	lw.Close()
}

func ringCapacity(c config.PingMonConfig) int {
	n := c.RetentionMin*60*1000/c.IntervalMs + 16
	if n > maxRingSamples {
		n = maxRingSamples
	}
	return n
}

func (m *Monitor) startLocked() {
	m.mu.Lock()
	if m.running {
		m.mu.Unlock()
		return
	}
	c := m.cfg
	ctx, cancel := context.WithCancel(context.Background())
	m.cancel = cancel
	m.running = true
	m.started = m.deps.Now()
	names := c.ActiveTargets()
	ts := make([]*target, 0, len(names))
	for _, n := range names {
		ts = append(ts, &target{id: n, host: n, mon: m, ring: NewRing(ringCapacity(c)), lastCode: 0})
	}
	m.targets = ts
	m.mu.Unlock()

	m.sigMu.Lock()
	m.lastWifiSampleAt = time.Time{}
	m.lastWifiPct = 0
	m.lastWifiOK = false
	m.lastVPNSampleAt = time.Time{}
	m.lastVPNName = ""
	m.sigMu.Unlock()

	for _, t := range ts {
		m.wg.Add(1)
		go func(t *target) {
			defer m.wg.Done()
			t.run(ctx, c)
		}(t)
	}
}

func (m *Monitor) stopLocked() {
	m.mu.Lock()
	if !m.running {
		m.mu.Unlock()
		return
	}
	m.running = false
	cancel := m.cancel
	m.mu.Unlock()
	cancel()
	m.wg.Wait()
}

// Resolve forces every target to re-resolve its address on its next tick.
func (m *Monitor) Resolve() {
	m.mu.RLock()
	defer m.mu.RUnlock()
	for _, t := range m.targets {
		t.forceResolve.Store(true)
	}
}

func (m *Monitor) target(id string) *target {
	m.mu.RLock()
	defer m.mu.RUnlock()
	for _, t := range m.targets {
		if t.id == id {
			return t
		}
	}
	return nil
}

// ---- per-target session ----

func (t *target) resolve(ctx context.Context) (net.IP, string) {
	d := t.mon.deps
	if t.host == config.GatewayKeyword {
		if d.Gateway == nil {
			return nil, "gateway lookup unavailable"
		}
		ip, err := d.Gateway()
		if err != nil || ip.To4() == nil {
			msg := "no gateway on primary adapter"
			if err != nil {
				msg = err.Error()
			}
			return nil, msg
		}
		return ip.To4(), ""
	}
	if ip := net.ParseIP(t.host); ip != nil {
		if ip4 := ip.To4(); ip4 != nil {
			return ip4, ""
		}
		return nil, "IPv6 not supported"
	}
	rctx, cancel := context.WithTimeout(ctx, resolveTimeout)
	defer cancel()
	ips, err := d.LookupIPv4(rctx, t.host)
	if err != nil {
		return nil, err.Error()
	}
	for _, ip := range ips {
		if ip4 := ip.To4(); ip4 != nil {
			return ip4, ""
		}
	}
	return nil, "no IPv4 address"
}

func (t *target) run(ctx context.Context, c config.PingMonConfig) {
	d := t.mon.deps
	interval := time.Duration(c.IntervalMs) * time.Millisecond
	timeout := time.Duration(c.TimeoutMs) * time.Millisecond
	auto := strings.EqualFold(c.Source, "auto")

	var lastResolve, lastSrc time.Time
	var srcIP net.IP
	var srcErr error
	srcLabel := pingPayloadLabel
	if !auto {
		srcLabel = c.Source
	}

	for {
		start := d.Now()

		// (re)resolve when due
		t.mu.RLock()
		ip := t.ip
		t.mu.RUnlock()
		age := start.Sub(lastResolve)
		refresh := hostRefresh
		if t.host == config.GatewayKeyword {
			refresh = gatewayRefresh
		}
		if net.ParseIP(t.host) != nil {
			refresh = 24 * time.Hour
		}
		if ip == nil {
			refresh = unresolvedRetry
		}
		if lastResolve.IsZero() || age >= refresh || t.forceResolve.Swap(false) {
			nip, msg := t.resolve(ctx)
			lastResolve = start
			t.mu.Lock()
			if nip != nil {
				t.ip, t.resolveE = nip, ""
			} else {
				// Keep the last known IP for hostnames on transient lookup failure.
				t.resolveE = msg
				if t.host == config.GatewayKeyword {
					t.ip = nil
				}
			}
			ip = t.ip
			t.mu.Unlock()
		}

		var smp Sample
		smp.T = start.UnixMilli()
		if pct, ok := t.mon.sampleWifiSignal(start, interval); ok {
			smp.WifiSignal = pct
			smp.HasWifi = true
		}
		smp.VPN = t.mon.sampleVPN(start, interval)
		switch {
		case ip == nil:
			code := uint32(CodeResolveFailed)
			if t.host == config.GatewayKeyword {
				code = CodeGatewayUnknown
			}
			smp.Status, smp.Code = StatusError, code
		default:
			if !auto && (srcIP == nil || start.Sub(lastSrc) >= sourceIPRefresh) {
				lastSrc = start
				if d.SourceIP == nil {
					srcIP, srcErr = nil, errors.New("no adapter lookup")
				} else {
					srcIP, srcErr = d.SourceIP(c.Source)
				}
			}
			if !auto && (srcErr != nil || srcIP == nil) {
				smp.Status, smp.Code = StatusError, CodeSourceNotFound
				srcIP = nil
			} else {
				var src net.IP
				if !auto {
					src = srcIP
				}
				smp = t.ping(src, ip, timeout, smp)
			}
		}
		t.record(smp, ip, srcLabel)

		// wait remaining interval (measured from send start, like PingTracer)
		wait := interval - d.Now().Sub(start)
		if wait < time.Millisecond {
			wait = time.Millisecond
		}
		tm := time.NewTimer(wait)
		select {
		case <-ctx.Done():
			tm.Stop()
			return
		case <-tm.C:
		}
		if ctx.Err() != nil {
			return
		}
	}
}

// ping performs one echo and classifies it.
func (t *target) ping(src, dst net.IP, timeout time.Duration, s Sample) Sample {
	res := t.mon.deps.Pinger.Echo(src, dst, 0, timeout)
	switch res.Status {
	case icmp.StatusOK:
		s.Status, s.RTT = StatusOK, float32(res.RTT)
	case icmp.StatusTimeout:
		s.Status = StatusTimeout
	case icmp.StatusBlocked:
		s.Status, s.Code = StatusBlocked, res.Code
	default:
		s.Status, s.Code = StatusError, res.Code
		if src != nil && t.mon.deps.IsBlocked(res.Err) {
			s.Status = StatusBlocked
		}
	}
	return s
}

func (t *target) record(s Sample, ip net.IP, srcLabel string) {
	t.mu.Lock()
	t.ring.Push(s)
	if s.Status == StatusOK {
		t.okTotal++
	} else {
		t.failTotal++
	}
	t.lastStat, t.lastCode = s.Status, s.Code
	t.blocked = s.Status == StatusBlocked
	t.mu.Unlock()

	m := t.mon
	m.mu.RLock()
	lw := m.logw
	m.mu.RUnlock()
	if lw != nil {
		ipStr := ""
		if ip != nil {
			ipStr = ip.String()
		}
		lw.Log(LogEntry{
			T:             time.UnixMilli(s.T),
			Target:        t.host,
			IP:            ipStr,
			Source:        srcLabel,
			Status:        s.Status,
			RTT:           s.RTT,
			WifiSignal:    s.WifiSignal,
			HasWifiSignal: s.HasWifi,
			VPN:           s.VPN,
		})
	}
}

func (m *Monitor) sampleVPN(now time.Time, interval time.Duration) string {
	if m.deps.VPN == nil {
		return ""
	}
	period := interval
	if period < minWifiSamplePeriod {
		period = minWifiSamplePeriod
	}

	m.sigMu.Lock()
	defer m.sigMu.Unlock()

	if !m.lastVPNSampleAt.IsZero() && now.Sub(m.lastVPNSampleAt) >= 0 && now.Sub(m.lastVPNSampleAt) < period {
		return m.lastVPNName
	}

	name := strings.TrimSpace(m.deps.VPN())
	m.lastVPNSampleAt = now
	m.lastVPNName = name
	return name
}

func (m *Monitor) sampleWifiSignal(now time.Time, interval time.Duration) (uint8, bool) {
	if m.deps.WifiSignal == nil {
		return 0, false
	}
	period := interval
	if period < minWifiSamplePeriod {
		period = minWifiSamplePeriod
	}

	m.sigMu.Lock()
	defer m.sigMu.Unlock()

	if !m.lastWifiSampleAt.IsZero() && now.Sub(m.lastWifiSampleAt) < period {
		return m.lastWifiPct, m.lastWifiOK
	}

	pct, connected, err := m.deps.WifiSignal()
	m.lastWifiSampleAt = now
	if err != nil || !connected {
		m.lastWifiPct = 0
		m.lastWifiOK = false
		return 0, false
	}
	if pct < 0 {
		pct = 0
	} else if pct > 100 {
		pct = 100
	}
	m.lastWifiPct = uint8(pct)
	m.lastWifiOK = true
	return m.lastWifiPct, true
}

// ---- read side ----

// TargetStatus is the per-target summary returned by /api/pingmon/status.
type TargetStatus struct {
	ID        string `json:"id"`
	Name      string `json:"name"`
	IP        string `json:"ip"`
	Display   string `json:"display"`
	Stats     Stats  `json:"stats"`
	OKTotal   uint64 `json:"ok_total"`
	FailTotal uint64 `json:"fail_total"`
	LastState string `json:"last_status"`
	LastCode  uint32 `json:"last_code"`
	Blocked   bool   `json:"blocked"`
	Note      string `json:"note,omitempty"`
	Samples   int    `json:"samples"`
}

// Status is the full summary (no history).
type Status struct {
	Running     bool           `json:"running"`
	Gen         int64          `json:"gen"`
	NowMs       int64          `json:"now_ms"`
	Preset      string         `json:"preset"`
	IntervalMs  int            `json:"interval_ms"`
	TimeoutMs   int            `json:"timeout_ms"`
	Source      string         `json:"source"`
	Adapters    []string       `json:"adapters,omitempty"`
	RateWarning string         `json:"rate_warning,omitempty"`
	LogMode     string         `json:"log_mode"`
	LogDir      string         `json:"log_dir,omitempty"`
	LogError    string         `json:"log_error,omitempty"`
	LogDropped  uint64         `json:"log_dropped,omitempty"`
	OKTotal           uint64         `json:"ok_total"`
	FailTotal         uint64         `json:"fail_total"`
	WifiSignalPercent *int           `json:"wifi_signal_percent,omitempty"`
	Targets           []TargetStatus `json:"targets"`
}

func blockedNote(source string) string {
	return "Sends bound to adapter \"" + source + "\" are being denied by the OS (a VPN such as Cloudflare WARP or a firewall blocks the physical adapter). Switch source to auto."
}

// Status builds the summary.
func (m *Monitor) Status() Status {
	m.mu.RLock()
	c := m.cfg
	ts := append([]*target(nil), m.targets...)
	st := Status{Running: m.running, Gen: m.gen.Load(), NowMs: m.deps.Now().UnixMilli(), Preset: c.ActivePreset,
		IntervalMs: c.IntervalMs, TimeoutMs: c.TimeoutMs, Source: c.Source, Adapters: m.AdapterNames(), LogMode: c.LogMode}
	lw := m.logw
	m.mu.RUnlock()

	if c.IntervalMs < heavyRateWarnMs {
		st.RateWarning = "Pinging faster than 2 per second can trigger ICMP rate limiting on routers and show false packet loss."
	}
	if st.Running {
		m.sigMu.Lock()
		if m.lastWifiOK {
			v := int(m.lastWifiPct)
			st.WifiSignalPercent = &v
		}
		m.sigMu.Unlock()
	}
	if lw != nil {
		st.LogDir, st.LogError, st.LogDropped = lw.Dir(), lw.LastError(), lw.Dropped()
	}
	from := m.deps.Now().Add(-time.Duration(c.StatsWindowSec) * time.Second).UnixMilli()
	st.Targets = make([]TargetStatus, 0, len(ts))
	for _, t := range ts {
		t.mu.RLock()
		ts := TargetStatus{ID: t.id, Name: t.host, OKTotal: t.okTotal, FailTotal: t.failTotal,
			LastState: t.lastStat.String(), LastCode: t.lastCode, Blocked: t.blocked,
			Stats: t.ring.StatsSince(from), Samples: t.ring.Len()}
		if t.ip != nil {
			ts.IP = t.ip.String()
		}
		ts.Display = t.host
		if ts.IP != "" && ts.IP != t.host {
			ts.Display = t.host + " [" + ts.IP + "]"
		}
		switch {
		case t.blocked:
			ts.Note = blockedNote(c.Source)
		case t.resolveE != "" && t.ip == nil:
			ts.Note = "Unresolved: " + t.resolveE
		}
		t.mu.RUnlock()
		st.OKTotal += ts.OKTotal
		st.FailTotal += ts.FailTotal
		st.Targets = append(st.Targets, ts)
	}
	return st
}

// VPNChange records the active VPN adapter name (or "" when none) at timestamp T (unix ms).
type VPNChange struct {
	T   int64  `json:"t"`
	VPN string `json:"vpn"`
}

// HistoryData holds compact sample tuples and VPN state transitions for a target window.
type HistoryData struct {
	Samples    [][]float64 `json:"samples"`
	VPNChanges []VPNChange `json:"vpn_changes"`
}

// History returns samples of one target newer than since (unix ms), oldest
// first, as compact tuples [t_ms, rtt_ms or -1, status_code] (with optional
// 4th element wifi_signal_percent when connected).
func (m *Monitor) History(id string, since int64) ([][]float64, bool) {
	t := m.target(id)
	if t == nil {
		return nil, false
	}
	t.mu.RLock()
	ss := t.ring.Since(since)
	t.mu.RUnlock()
	return compact(ss), true
}

// HistoryWithVPN returns compact sample tuples and VPN state transitions for one target
// newer than since (unix ms).
func (m *Monitor) HistoryWithVPN(id string, since int64) (HistoryData, bool) {
	t := m.target(id)
	if t == nil {
		return HistoryData{}, false
	}
	t.mu.RLock()
	ss := t.ring.Since(since)
	t.mu.RUnlock()
	samples := compact(ss)
	if samples == nil {
		samples = [][]float64{}
	}
	return HistoryData{
		Samples:    samples,
		VPNChanges: extractWindowVPNChanges(ss),
	}, true
}

func extractWindowVPNChanges(ss []Sample) []VPNChange {
	if len(ss) == 0 {
		return []VPNChange{}
	}
	out := []VPNChange{{T: ss[0].T, VPN: ss[0].VPN}}
	prev := ss[0].VPN
	for i := 1; i < len(ss); i++ {
		if ss[i].VPN != prev {
			out = append(out, VPNChange{T: ss[i].T, VPN: ss[i].VPN})
			prev = ss[i].VPN
		}
	}
	return out
}

func compact(ss []Sample) [][]float64 {
	out := make([][]float64, len(ss))
	for i, s := range ss {
		rtt := float64(-1)
		if s.Status == StatusOK {
			rtt = float64(s.RTT)
		}
		if s.HasWifi {
			out[i] = []float64{float64(s.T), rtt, float64(s.Status), float64(s.WifiSignal)}
		} else {
			out[i] = []float64{float64(s.T), rtt, float64(s.Status)}
		}
	}
	return out
}

// Delta returns new compact samples per target since the cursors map and
// advances the cursors. Used by the SSE stream.
func (m *Monitor) Delta(cursors map[string]int64) map[string][][]float64 {
	raw := m.collectDeltaSamples(cursors)
	out := map[string][][]float64{}
	for id, ss := range raw {
		out[id] = compact(ss)
	}
	return out
}

func (m *Monitor) collectDeltaSamples(cursors map[string]int64) map[string][]Sample {
	m.mu.RLock()
	ts := append([]*target(nil), m.targets...)
	m.mu.RUnlock()
	out := map[string][]Sample{}
	for _, t := range ts {
		cur, ok := cursors[t.id]
		t.mu.RLock()
		if !ok {
			// first call: start from "now" so we don't resend history
			if n := t.ring.Len(); n > 0 {
				cur = t.ring.At(n - 1).T
			}
			cursors[t.id] = cur
			t.mu.RUnlock()
			continue
		}
		ss := t.ring.Since(cur)
		t.mu.RUnlock()
		if len(ss) > 0 {
			cursors[t.id] = ss[len(ss)-1].T
			out[t.id] = ss
		}
	}
	return out
}

// DeltaTracker tracks per-target sample cursors and the last emitted VPN state across SSE ticks.
type DeltaTracker struct {
	mon     *Monitor
	cursors map[string]int64
	lastVPN string
}

// NewDeltaTracker seeds cursors at the latest samples of existing targets and
// initializes the baseline VPN state.
func (m *Monitor) NewDeltaTracker() *DeltaTracker {
	cursors := make(map[string]int64)
	_ = m.collectDeltaSamples(cursors)

	m.mu.RLock()
	ts := append([]*target(nil), m.targets...)
	m.mu.RUnlock()

	var latestT int64 = -1
	var latestVPN string
	for _, t := range ts {
		t.mu.RLock()
		if n := t.ring.Len(); n > 0 {
			s := t.ring.At(n - 1)
			if s.T >= latestT {
				latestT = s.T
				latestVPN = s.VPN
			}
		}
		t.mu.RUnlock()
	}
	return &DeltaTracker{
		mon:     m,
		cursors: cursors,
		lastVPN: latestVPN,
	}
}

// Next returns new compact sample tuples since the previous call and any VPN
// transitions that occurred in chronological order.
func (dt *DeltaTracker) Next() (map[string][][]float64, []VPNChange) {
	raw := dt.mon.collectDeltaSamples(dt.cursors)
	out := make(map[string][][]float64, len(raw))
	var ordered []Sample
	for id, ss := range raw {
		out[id] = compact(ss)
		ordered = append(ordered, ss...)
	}
	if len(ordered) == 0 {
		return out, nil
	}
	sort.SliceStable(ordered, func(i, j int) bool { return ordered[i].T < ordered[j].T })
	var changes []VPNChange
	for _, s := range ordered {
		if s.VPN != dt.lastVPN {
			changes = append(changes, VPNChange{T: s.T, VPN: s.VPN})
			dt.lastVPN = s.VPN
		}
	}
	return out, changes
}

// ExportRows returns every in-memory sample of all targets as CSV rows
// (without header), sorted by time.
func (m *Monitor) ExportRows() [][]string {
	m.mu.RLock()
	ts := append([]*target(nil), m.targets...)
	src := m.cfg.Source
	m.mu.RUnlock()
	type row struct {
		t int64
		r []string
	}
	var rows []row
	for _, t := range ts {
		t.mu.RLock()
		ip := ""
		if t.ip != nil {
			ip = t.ip.String()
		}
		for i := 0; i < t.ring.Len(); i++ {
			s := t.ring.At(i)
			e := LogEntry{
				T:             time.UnixMilli(s.T),
				Target:        t.host,
				IP:            ip,
				Source:        src,
				Status:        s.Status,
				RTT:           s.RTT,
				WifiSignal:    s.WifiSignal,
				HasWifiSignal: s.HasWifi,
				VPN:           s.VPN,
			}
			rows = append(rows, row{s.T, e.record()})
		}
		t.mu.RUnlock()
	}
	sort.SliceStable(rows, func(i, j int) bool { return rows[i].t < rows[j].t })
	out := make([][]string, len(rows))
	for i := range rows {
		out[i] = rows[i].r
	}
	return out
}

// AdapterNames lists selectable source adapters.
func (m *Monitor) AdapterNames() []string {
	if m.deps.Adapters == nil {
		return []string{}
	}
	n := m.deps.Adapters()
	if n == nil {
		n = []string{}
	}
	return n
}

// CurrentTargets returns target IDs currently being monitored.
func (m *Monitor) CurrentTargets() []string {
	m.mu.RLock()
	defer m.mu.RUnlock()
	if len(m.targets) > 0 {
		out := make([]string, 0, len(m.targets))
		for _, t := range m.targets {
			out = append(out, t.id)
		}
		return out
	}
	return m.cfg.ActiveTargets()
}

// SavePresetTargets creates or updates a preset with the specified targets,
// sets it as ActivePreset, and applies the updated config.
func (m *Monitor) SavePresetTargets(name string, targets []string) (config.PingMonConfig, error) {
	if len(targets) == 0 {
		return m.Config(), errors.New("cannot save preset with empty targets")
	}

	m.mu.RLock()
	cfg := m.cfg.Clone()
	m.mu.RUnlock()

	if err := cfg.SavePreset(name, targets); err != nil {
		return m.Config(), err
	}
	if err := cfg.Validate(); err != nil {
		return m.Config(), err
	}

	m.Apply(cfg)
	return m.Config(), nil
}

// SavePreset saves the currently monitored targets as a named preset,
// sets it as ActivePreset, and applies the config.
func (m *Monitor) SavePreset(name string) (config.PingMonConfig, error) {
	targets := m.CurrentTargets()
	if len(targets) == 0 {
		return m.Config(), errors.New("no targets currently monitored to save")
	}
	return m.SavePresetTargets(name, targets)
}

// DeletePreset removes a preset by name (cannot delete "Default").
// If the deleted preset was active, switches ActivePreset to "Default".
func (m *Monitor) DeletePreset(name string) (config.PingMonConfig, error) {
	m.mu.RLock()
	cfg := m.cfg.Clone()
	m.mu.RUnlock()

	if err := cfg.DeletePreset(name); err != nil {
		return m.Config(), err
	}
	if err := cfg.Validate(); err != nil {
		return m.Config(), err
	}

	m.Apply(cfg)
	return m.Config(), nil
}

