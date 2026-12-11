package trace

import (
	"context"
	"errors"
	"fmt"
	"math"
	"net"
	"sort"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/icmp"
	"github.com/DarkTama/TsundereRoute/internal/routing"
)

const (
	// DefaultMaxHops is used when StartRequest.MaxHops is omitted (0).
	DefaultMaxHops = 30
	// MinMaxHops is the lowest valid max_hops value.
	MinMaxHops = 1
	// MaxAllowedHops is the highest valid max_hops value.
	MaxAllowedHops = 64

	// DefaultRoundInterval is the target cadence between MTR rounds per adapter.
	DefaultRoundInterval = time.Second
	// DefaultProbeTimeout is the per-TTL ICMP echo timeout.
	DefaultProbeTimeout = time.Second
	// DefaultIdleTimeout stops an active trace if no SSE subscriber is connected for this long.
	DefaultIdleTimeout = 60 * time.Second

	resolveTimeout = 4 * time.Second
	rdnsTimeout    = 2 * time.Second
)

// Deps holds OS-facing collaborators; tests replace them with fakes.
type Deps struct {
	Pinger        icmp.Pinger
	LookupIPv4    func(ctx context.Context, host string) ([]net.IP, error)
	ReverseLookup func(ctx context.Context, ip string) (string, error)
	Adapters      func() ([]routing.AdapterDetail, error)
	Now           func() time.Time
}

// SystemDeps wires the real OS implementations.
func SystemDeps() Deps {
	return Deps{
		Pinger: icmp.System(),
		LookupIPv4: func(ctx context.Context, host string) ([]net.IP, error) {
			return net.DefaultResolver.LookupIP(ctx, "ip4", host)
		},
		ReverseLookup: func(ctx context.Context, ip string) (string, error) {
			names, err := net.DefaultResolver.LookupAddr(ctx, ip)
			if err != nil || len(names) == 0 {
				return "", err
			}
			return strings.TrimSuffix(strings.TrimSpace(names[0]), "."), nil
		},
		Adapters: routing.GetAdaptersAddressesNative,
		Now:      time.Now,
	}
}

// Option customizes a Manager (primarily timing parameters for tests).
type Option func(*Manager)

// WithRoundInterval overrides the interval between MTR rounds.
func WithRoundInterval(d time.Duration) Option {
	return func(m *Manager) {
		if d > 0 {
			m.roundInterval = d
		}
	}
}

// WithProbeTimeout overrides the per-hop echo timeout.
func WithProbeTimeout(d time.Duration) Option {
	return func(m *Manager) {
		if d > 0 {
			m.probeTimeout = d
		}
	}
}

// WithIdleTimeout overrides the no-subscriber auto-stop duration.
func WithIdleTimeout(d time.Duration) Option {
	return func(m *Manager) {
		if d > 0 {
			m.idleTimeout = d
		}
	}
}

// StartRequest configures a multi-adapter MTR trace.
type StartRequest struct {
	Target   string   `json:"target"`
	Adapters []string `json:"adapters,omitempty"`
	MaxHops  int      `json:"max_hops,omitempty"`
}

// SessionStatus is the snapshot for one adapter session.
type SessionStatus struct {
	Adapter   string     `json:"adapter"`
	SourceIP  string     `json:"source_ip"`
	Blocked   bool       `json:"blocked,omitempty"`
	Rounds    int        `json:"rounds"`
	Reached   bool       `json:"reached"`
	Verdict   Verdict    `json:"verdict"`
	Hops      []HopStats `json:"hops"`
	LastError string     `json:"last_error,omitempty"`
}

// Status is the full snapshot returned by /api/trace/status and /api/trace/stream.
type Status struct {
	Running     bool            `json:"running"`
	Gen         int64           `json:"gen"`
	Target      string          `json:"target"`
	TargetIP    string          `json:"target_ip"`
	MaxHops     int             `json:"max_hops"`
	StartedAtMs int64           `json:"started_at_ms,omitempty"`
	UpdatedAtMs int64           `json:"updated_at_ms"`
	Sessions    []SessionStatus `json:"sessions"`
}

// ValidateTarget checks that target is a valid IPv4 address or DNS hostname.
func ValidateTarget(target string) error {
	t := strings.TrimSpace(target)
	if t == "" || len(t) > 253 {
		return fmt.Errorf("target must be a non-empty hostname or IPv4 address")
	}
	if strings.ContainsAny(t, " \t\r\n/\\:@?#[]") {
		return fmt.Errorf("invalid characters in target %q", target)
	}
	if ip := net.ParseIP(t); ip != nil {
		if ip.To4() == nil {
			return fmt.Errorf("IPv6 targets are not supported")
		}
		return nil
	}

	host := strings.TrimSuffix(t, ".")
	if host == "" || len(host) > 253 {
		return fmt.Errorf("invalid hostname %q", target)
	}
	labels := strings.Split(host, ".")
	for _, label := range labels {
		if len(label) == 0 || len(label) > 63 {
			return fmt.Errorf("invalid hostname %q", target)
		}
		if label[0] == '-' || label[len(label)-1] == '-' {
			return fmt.Errorf("invalid hostname %q", target)
		}
		for i := 0; i < len(label); i++ {
			c := label[i]
			isAlphaNum := (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
			if !isAlphaNum && c != '-' {
				return fmt.Errorf("invalid hostname %q", target)
			}
		}
	}
	// Reject malformed dotted numbers like "999.999.999.999" that aren't valid IPv4.
	last := labels[len(labels)-1]
	if isAllDigits(last) {
		return fmt.Errorf("invalid IPv4 address %q", target)
	}
	return nil
}

func isAllDigits(s string) bool {
	if s == "" {
		return false
	}
	for i := 0; i < len(s); i++ {
		if s[i] < '0' || s[i] > '9' {
			return false
		}
	}
	return true
}

// ValidateMaxHops checks that maxHops (after applying default) is in 1..64.
func ValidateMaxHops(maxHops int) (int, error) {
	if maxHops == 0 {
		return DefaultMaxHops, nil
	}
	if maxHops < MinMaxHops || maxHops > MaxAllowedHops {
		return 0, fmt.Errorf("max_hops must be between %d and %d", MinMaxHops, MaxAllowedHops)
	}
	return maxHops, nil
}

// Manager coordinates the active MTR trace (at most one at a time).
type Manager struct {
	deps          Deps
	roundInterval time.Duration
	probeTimeout  time.Duration
	idleTimeout   time.Duration

	opMu sync.Mutex // serialises Start/Stop/Close

	mu          sync.RWMutex
	running     bool
	runID       uint64
	target      string
	targetIP    net.IP
	maxHops     int
	startedAt   time.Time
	updatedAt   time.Time
	sessions    []*session
	cancel      context.CancelFunc
	wg          sync.WaitGroup
	gen         atomic.Int64
	subscribers map[chan struct{}]struct{}
	idleTimer   *time.Timer
	rdns        *rdnsCache
}

// New creates an idle trace Manager.
func New(d Deps, opts ...Option) *Manager {
	if d.Now == nil {
		d.Now = time.Now
	}
	if d.LookupIPv4 == nil {
		d.LookupIPv4 = func(ctx context.Context, host string) ([]net.IP, error) {
			return nil, errors.New("IPv4 lookup unavailable")
		}
	}
	m := &Manager{
		deps:          d,
		roundInterval: DefaultRoundInterval,
		probeTimeout:  DefaultProbeTimeout,
		idleTimeout:   DefaultIdleTimeout,
		subscribers:   make(map[chan struct{}]struct{}),
		rdns:          newRdnsCache(d.ReverseLookup),
	}
	for _, opt := range opts {
		if opt != nil {
			opt(m)
		}
	}
	return m
}

// Start validates the request, resolves the target, stops any running trace, and
// starts parallel MTR sessions for the selected adapters.
func (m *Manager) Start(ctx context.Context, req StartRequest) (Status, error) {
	target := strings.TrimSpace(req.Target)
	if err := ValidateTarget(target); err != nil {
		return Status{}, err
	}
	maxHops, err := ValidateMaxHops(req.MaxHops)
	if err != nil {
		return Status{}, err
	}
	if m.deps.Pinger == nil {
		return Status{}, errors.New("ICMP pinger unavailable")
	}

	dstIP, err := m.resolveTarget(ctx, target)
	if err != nil {
		return Status{}, err
	}

	selected, err := m.resolveAdapters(req.Adapters)
	if err != nil {
		return Status{}, err
	}

	m.opMu.Lock()
	defer m.opMu.Unlock()

	m.stopLocked()

	runCtx, cancel := context.WithCancel(context.Background())
	now := m.deps.Now()

	sessions := make([]*session, len(selected))
	for i, sel := range selected {
		sessions[i] = newSession(m, sel.name, sel.ip, dstIP, maxHops)
	}

	m.mu.Lock()
	m.running = true
	m.runID++
	m.target = target
	m.targetIP = dstIP
	m.maxHops = maxHops
	m.startedAt = now
	m.updatedAt = now
	m.sessions = sessions
	m.cancel = cancel
	if len(m.subscribers) == 0 {
		m.armIdleTimerLocked()
	} else {
		m.stopIdleTimerLocked()
	}
	m.mu.Unlock()

	for _, s := range sessions {
		m.wg.Add(1)
		go func(sess *session) {
			defer m.wg.Done()
			sess.run(runCtx)
		}(s)
	}

	m.gen.Add(1)
	m.notifySubscribers()
	return m.Status(), nil
}

// Stop halts the active trace while retaining the last collected hops and verdicts.
func (m *Manager) Stop() Status {
	m.opMu.Lock()
	defer m.opMu.Unlock()

	if m.stopLocked() {
		m.gen.Add(1)
		m.notifySubscribers()
	}
	return m.Status()
}

// Close stops any active trace and cleans up background timers.
func (m *Manager) Close() {
	m.Stop()
	m.mu.Lock()
	m.stopIdleTimerLocked()
	m.mu.Unlock()
}

func (m *Manager) stopLocked() bool {
	m.mu.Lock()
	if !m.running {
		m.stopIdleTimerLocked()
		m.mu.Unlock()
		return false
	}
	m.running = false
	cancel := m.cancel
	m.cancel = nil
	m.updatedAt = m.deps.Now()
	m.stopIdleTimerLocked()
	m.mu.Unlock()

	if cancel != nil {
		cancel()
	}
	m.wg.Wait()
	return true
}

func (m *Manager) armIdleTimerLocked() {
	m.stopIdleTimerLocked()
	runID := m.runID
	m.idleTimer = time.AfterFunc(m.idleTimeout, func() {
		m.mu.RLock()
		stillIdle := m.running && len(m.subscribers) == 0 && m.runID == runID
		m.mu.RUnlock()
		if stillIdle {
			m.Stop()
		}
	})
}

func (m *Manager) stopIdleTimerLocked() {
	if m.idleTimer != nil {
		m.idleTimer.Stop()
		m.idleTimer = nil
	}
}

// Subscribe registers an SSE stream listener and cancels any pending no-subscriber
// auto-stop timer. Call the returned cleanup function when the stream closes.
func (m *Manager) Subscribe() (<-chan struct{}, func()) {
	ch := make(chan struct{}, 1)
	m.mu.Lock()
	m.subscribers[ch] = struct{}{}
	m.stopIdleTimerLocked()
	m.mu.Unlock()

	var once sync.Once
	cancel := func() {
		once.Do(func() {
			m.mu.Lock()
			delete(m.subscribers, ch)
			if m.running && len(m.subscribers) == 0 {
				m.armIdleTimerLocked()
			}
			m.mu.Unlock()
		})
	}
	return ch, cancel
}

func (m *Manager) notifySubscribers() {
	m.mu.RLock()
	for ch := range m.subscribers {
		select {
		case ch <- struct{}{}:
		default:
		}
	}
	m.mu.RUnlock()
}

// Status returns a snapshot of the current or most recent trace.
func (m *Manager) Status() Status {
	m.mu.RLock()
	running := m.running
	target := m.target
	targetIP := ""
	if m.targetIP != nil {
		targetIP = m.targetIP.String()
	}
	maxHops := m.maxHops
	var startedAtMs int64
	if !m.startedAt.IsZero() {
		startedAtMs = m.startedAt.UnixMilli()
	}
	updatedAtMs := m.updatedAt.UnixMilli()
	if m.updatedAt.IsZero() {
		updatedAtMs = m.deps.Now().UnixMilli()
	}
	sessions := append([]*session(nil), m.sessions...)
	m.mu.RUnlock()

	out := Status{
		Running:     running,
		Gen:         m.gen.Load(),
		Target:      target,
		TargetIP:    targetIP,
		MaxHops:     maxHops,
		StartedAtMs: startedAtMs,
		UpdatedAtMs: updatedAtMs,
		Sessions:    make([]SessionStatus, 0, len(sessions)),
	}
	for _, s := range sessions {
		out.Sessions = append(out.Sessions, s.snapshot())
	}
	return out
}

func (m *Manager) resolveTarget(ctx context.Context, target string) (net.IP, error) {
	if ip := net.ParseIP(target); ip != nil {
		if ip4 := ip.To4(); ip4 != nil {
			return ip4, nil
		}
		return nil, errors.New("IPv6 targets are not supported")
	}
	rctx, cancel := context.WithTimeout(ctx, resolveTimeout)
	defer cancel()
	ips, err := m.deps.LookupIPv4(rctx, target)
	if err != nil {
		return nil, fmt.Errorf("could not resolve %q: %w", target, err)
	}
	for _, ip := range ips {
		if ip4 := ip.To4(); ip4 != nil {
			return ip4, nil
		}
	}
	return nil, fmt.Errorf("no IPv4 address found for %q", target)
}

type selectedAdapter struct {
	name string
	ip   net.IP
}

func (m *Manager) resolveAdapters(requested []string) ([]selectedAdapter, error) {
	if m.deps.Adapters == nil {
		return nil, errors.New("adapter enumeration unavailable")
	}
	all, err := m.deps.Adapters()
	if err != nil {
		return nil, fmt.Errorf("failed to list adapters: %w", err)
	}

	usable := make([]selectedAdapter, 0, len(all))
	nonVirtual := make([]selectedAdapter, 0, len(all))
	for _, a := range all {
		if a.IfType == 24 || a.OperStatus != 1 {
			continue
		}
		ip := firstUsableIPv4(a)
		if ip == nil {
			continue
		}
		sa := selectedAdapter{name: a.Name, ip: ip}
		usable = append(usable, sa)
		if !a.IsVirtualOrTunnel {
			nonVirtual = append(nonVirtual, sa)
		}
	}

	if len(requested) == 0 {
		chosen := nonVirtual
		if len(chosen) == 0 {
			chosen = usable
		}
		if len(chosen) == 0 {
			return nil, errors.New("no connected IPv4 adapters available")
		}
		sort.Slice(chosen, func(i, j int) bool {
			return strings.ToLower(chosen[i].name) < strings.ToLower(chosen[j].name)
		})
		return chosen, nil
	}

	seen := make(map[string]bool, len(requested))
	chosen := make([]selectedAdapter, 0, len(requested))
	for _, reqName := range requested {
		trimmed := strings.TrimSpace(reqName)
		if trimmed == "" {
			continue
		}
		var match *selectedAdapter
		for i := range usable {
			if strings.EqualFold(usable[i].name, trimmed) {
				match = &usable[i]
				break
			}
		}
		if match == nil {
			return nil, fmt.Errorf("adapter %q is not connected or has no IPv4 address", trimmed)
		}
		key := strings.ToLower(match.name)
		if !seen[key] {
			seen[key] = true
			chosen = append(chosen, *match)
		}
	}
	if len(chosen) == 0 {
		return nil, errors.New("select at least one adapter")
	}
	return chosen, nil
}

func firstUsableIPv4(a routing.AdapterDetail) net.IP {
	candidates := a.IPv4s
	if len(candidates) == 0 && a.IPv4 != nil {
		candidates = []net.IP{a.IPv4}
	}
	for _, ip := range candidates {
		ip4 := ip.To4()
		if ip4 == nil || ip4.IsLoopback() || ip4.IsLinkLocalUnicast() {
			continue
		}
		return ip4
	}
	return nil
}

// ---- per-adapter MTR session ----

type hopAccumulator struct {
	hop      int
	addr     string
	sent     int
	received int
	lastMs   float64
	mean     float64
	m2       float64
	bestMs   float64
	worstMs  float64
	isDest   bool
}

type session struct {
	mgr     *Manager
	adapter string
	srcIP   net.IP
	dstIP   net.IP
	maxHops int

	mu        sync.RWMutex
	hops      []hopAccumulator
	rounds    int
	destTTL   int
	probedMax int
	reached   bool
	blocked   bool
	lastError string
}

func newSession(mgr *Manager, adapter string, srcIP, dstIP net.IP, maxHops int) *session {
	hops := make([]hopAccumulator, maxHops)
	for i := range hops {
		hops[i] = hopAccumulator{hop: i + 1, lastMs: -1, bestMs: -1, worstMs: -1}
	}
	return &session{
		mgr:     mgr,
		adapter: adapter,
		srcIP:   srcIP,
		dstIP:   dstIP,
		maxHops: maxHops,
		hops:    hops,
	}
}

func (s *session) run(ctx context.Context) {
	for {
		roundStart := s.mgr.deps.Now()
		if !s.runRound(ctx) {
			return
		}

		s.mgr.mu.Lock()
		s.mgr.updatedAt = s.mgr.deps.Now()
		s.mgr.mu.Unlock()
		s.mgr.gen.Add(1)
		s.mgr.notifySubscribers()

		wait := s.mgr.roundInterval - s.mgr.deps.Now().Sub(roundStart)
		if wait > 0 {
			tm := time.NewTimer(wait)
			select {
			case <-ctx.Done():
				tm.Stop()
				return
			case <-tm.C:
			}
		} else if ctx.Err() != nil {
			return
		}
	}
}

func (s *session) runRound(ctx context.Context) bool {
	if ctx.Err() != nil {
		return false
	}

	s.mu.RLock()
	knownDestTTL := s.destTTL
	s.mu.RUnlock()

	probeCount := s.maxHops
	if knownDestTTL > 0 && knownDestTTL+2 < probeCount {
		probeCount = knownDestTTL + 2
	}

	// Probe all TTLs for this round concurrently so silent hops don't multiply round duration.
	results := make([]icmp.Result, probeCount)
	var wg sync.WaitGroup
	wg.Add(probeCount)
	for i := 0; i < probeCount; i++ {
		go func(idx, ttl int) {
			defer wg.Done()
			results[idx] = s.mgr.deps.Pinger.Echo(s.srcIP, s.dstIP, ttl, s.mgr.probeTimeout)
		}(i, i+1)
	}
	wg.Wait()

	if ctx.Err() != nil {
		return false
	}

	newDestTTL := 0
	maxProbedThisRound := 0
	roundBlocked := false
	var roundErr string

	s.mu.Lock()
	for i := 0; i < probeCount; i++ {
		ttl := i + 1
		res := results[i]
		maxProbedThisRound = ttl

		h := &s.hops[i]
		h.sent++

		answeredFromDest := false
		switch res.Status {
		case icmp.StatusOK:
			ipStr := s.dstIP.String()
			if res.Addr != nil && res.Addr.To4() != nil {
				ipStr = res.Addr.To4().String()
			}
			recordReply(h, ipStr, res.RTT)
			h.isDest = true
			answeredFromDest = true
			newDestTTL = ttl
			s.mgr.rdns.ensure(ipStr, func() { s.mgr.notifySubscribers() })

		case icmp.StatusTTLExpired:
			ipStr := ""
			if res.Addr != nil && res.Addr.To4() != nil {
				ipStr = res.Addr.To4().String()
			}
			if ipStr != "" {
				recordReply(h, ipStr, res.RTT)
				s.mgr.rdns.ensure(ipStr, func() { s.mgr.notifySubscribers() })
			} else {
				h.lastMs = -1
			}
			h.isDest = false
			if res.Addr != nil && res.Addr.Equal(s.dstIP) {
				h.isDest = true
				answeredFromDest = true
				newDestTTL = ttl
			}

		case icmp.StatusBlocked:
			h.lastMs = -1
			roundBlocked = true
			if res.Err != nil {
				roundErr = res.Err.Error()
			}

		case icmp.StatusTimeout:
			h.lastMs = -1

		default:
			h.lastMs = -1
			if res.Err != nil && roundErr == "" {
				roundErr = res.Err.Error()
			}
		}

		// If this TTL was already established as the destination hop and simply dropped
		// one echo, stop folding here rather than exposing TTL+1.
		stopAtKnownDest := !answeredFromDest && h.isDest && res.Status != icmp.StatusTTLExpired
		if stopAtKnownDest {
			newDestTTL = ttl
		}
		if answeredFromDest || stopAtKnownDest {
			break
		}
	}

	s.rounds++
	if newDestTTL > 0 {
		s.destTTL = newDestTTL
		s.reached = true
		for j := newDestTTL; j < len(s.hops); j++ {
			s.hops[j].isDest = false
		}
	} else {
		s.destTTL = 0
	}
	if maxProbedThisRound > s.probedMax {
		s.probedMax = maxProbedThisRound
	}
	s.blocked = roundBlocked
	s.lastError = roundErr
	s.mu.Unlock()
	return true
}

func recordReply(h *hopAccumulator, ip string, rtt float64) {
	h.addr = ip
	h.received++
	h.lastMs = rtt
	if h.received == 1 || rtt < h.bestMs {
		h.bestMs = rtt
	}
	if h.received == 1 || rtt > h.worstMs {
		h.worstMs = rtt
	}
	delta := rtt - h.mean
	h.mean += delta / float64(h.received)
	delta2 := rtt - h.mean
	h.m2 += delta * delta2
}

func (s *session) snapshot() SessionStatus {
	s.mu.RLock()
	rounds := s.rounds
	destTTL := s.destTTL
	probedMax := s.probedMax
	reached := s.reached
	blocked := s.blocked
	lastError := s.lastError

	limit := probedMax
	if destTTL > 0 {
		limit = destTTL
	}
	if limit > len(s.hops) {
		limit = len(s.hops)
	}

	hops := make([]HopStats, 0, limit)
	for i := 0; i < limit; i++ {
		h := s.hops[i]
		if h.sent == 0 {
			continue
		}
		addr := h.addr
		var host string
		if addr == "" {
			addr = "*"
		} else {
			host = s.mgr.rdns.get(addr)
		}
		lossPct := float64(h.sent-h.received) * 100.0 / float64(h.sent)
		avgMs, bestMs, worstMs, jitterMs, lastMs := -1.0, -1.0, -1.0, -1.0, -1.0
		if h.received > 0 {
			avgMs = h.mean
			bestMs = h.bestMs
			worstMs = h.worstMs
			jitterMs = math.Sqrt(h.m2 / float64(h.received))
			lastMs = h.lastMs
		}
		hops = append(hops, HopStats{
			Hop:      h.hop,
			Address:  addr,
			Hostname: host,
			Sent:     h.sent,
			Received: h.received,
			LossPct:  lossPct,
			LastMs:   lastMs,
			AvgMs:    avgMs,
			BestMs:   bestMs,
			WorstMs:  worstMs,
			JitterMs: jitterMs,
		})
	}
	s.mu.RUnlock()

	return SessionStatus{
		Adapter:   s.adapter,
		SourceIP:  s.srcIP.String(),
		Blocked:   blocked,
		Rounds:    rounds,
		Reached:   reached,
		Verdict:   ComputeVerdict(hops, rounds),
		Hops:      hops,
		LastError: lastError,
	}
}

// ---- async cached reverse DNS ----

type rdnsCache struct {
	lookup func(ctx context.Context, ip string) (string, error)

	mu      sync.RWMutex
	entries map[string]string
	pending map[string]bool
}

func newRdnsCache(lookup func(ctx context.Context, ip string) (string, error)) *rdnsCache {
	return &rdnsCache{
		lookup:  lookup,
		entries: make(map[string]string),
		pending: make(map[string]bool),
	}
}

func (c *rdnsCache) get(ip string) string {
	c.mu.RLock()
	host := c.entries[ip]
	c.mu.RUnlock()
	return host
}

func (c *rdnsCache) ensure(ip string, onResolved func()) {
	if c.lookup == nil || ip == "" || ip == "*" {
		return
	}
	c.mu.RLock()
	_, cached := c.entries[ip]
	inFlight := c.pending[ip]
	c.mu.RUnlock()
	if cached || inFlight {
		return
	}

	c.mu.Lock()
	if _, cached = c.entries[ip]; cached || c.pending[ip] {
		c.mu.Unlock()
		return
	}
	c.pending[ip] = true
	c.mu.Unlock()

	go func() {
		ctx, cancel := context.WithTimeout(context.Background(), rdnsTimeout)
		host, err := c.lookup(ctx, ip)
		cancel()

		host = strings.TrimSuffix(strings.TrimSpace(host), ".")
		if err != nil {
			host = ""
		}

		c.mu.Lock()
		c.entries[ip] = host
		delete(c.pending, ip)
		c.mu.Unlock()

		if host != "" && onResolved != nil {
			onResolved()
		}
	}()
}
