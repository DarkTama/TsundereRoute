package engine

import (
	"errors"
	"fmt"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/history"
	"github.com/DarkTama/TsundereRoute/internal/i18n"
	"github.com/DarkTama/TsundereRoute/internal/notify"
	"github.com/DarkTama/TsundereRoute/internal/probe"
	"github.com/DarkTama/TsundereRoute/internal/routing"
	"github.com/DarkTama/TsundereRoute/internal/wifi"
)

// Mode represents the failover operating mode
type Mode string

const (
	ModeAuto           Mode = "auto"
	ModeForcePrimary   Mode = "force_primary"
	ModeForceSecondary Mode = "force_secondary"

	minRoamSignalPercent     = 30
	minFailbackSignalPercent = 50
	wifiSkipDuration         = 2 * time.Minute
)

// ActiveLink represents which link is currently active
type ActiveLink string

const (
	LinkPrimary   ActiveLink = "primary"
	LinkSecondary ActiveLink = "secondary"
	LinkNone      ActiveLink = "none"
)

// ErrNoPrimary rejects routing switches when no primary adapter is configured (Wi-Fi-only mode).
var ErrNoPrimary = errors.New("no primary adapter configured (Wi-Fi only)")

// isElevated is replaced by tests.
var isElevated = routing.IsElevated

func wifiOnly(cfg *config.Config) bool { return cfg.PrimaryAdapter == "" }

// effectiveState is the routing mode and active link to act on. Without a
// primary adapter, Wi-Fi is the only link whatever was chosen before.
func effectiveState(cfg *config.Config, mode Mode, link ActiveLink) (Mode, ActiveLink) {
	if wifiOnly(cfg) {
		return ModeAuto, LinkSecondary
	}
	return mode, link
}

// Event represents a system or failover event
type Event struct {
	ID        int64     `json:"id"`
	Timestamp time.Time `json:"timestamp"`
	Level     string    `json:"level"` // "info", "success", "warn", "error", "tsundere"
	Title     string    `json:"title"`
	Message   string    `json:"message"`
}

// Recommendation holds a pending failover recommendation in ask_first mode
type Recommendation struct {
	Action    string    `json:"action"` // "switch_secondary" | "switch_primary" | "roam_wifi"
	Target    string    `json:"target"` // adapter name or SSID
	Title     string    `json:"title"`
	Message   string    `json:"message"`
	CreatedAt time.Time `json:"created_at"`
}

// Engine coordinates prober, routing manager, and wifi failover logic
type Engine struct {
	mu        sync.RWMutex
	cfg       *config.Config
	metricMgr *routing.MetricManager
	wifiMgr   *wifi.WifiManager
	prober    *probe.Prober
	notifier  notify.Notifier
	history   *history.Tracker

	mode                  Mode
	activeLink            ActiveLink
	pendingRecommendation *Recommendation
	lastToastTime         time.Time
	startTime             time.Time
	eventSeq              int64
	events                []Event
	maxEvents             int

	lastWifiTrigger  time.Time
	lastWifiRoam     time.Time
	roamingActive    bool
	fallbackSSID     string
	cachedActiveSSID string
	wifiSkipUntil    map[string]time.Time
	nowFn            func() time.Time

	subscribers  map[chan struct{}]struct{}
	onModeChange func(Mode)

	quoteMu       sync.Mutex    // guards the Dashboard quote below
	quoteState    i18n.Category // state category the line was picked for
	quoteCategory i18n.Category // category of the line itself
	quoteIndex    int
	autoQuoteNew  bool // an auto-mode line waits for its state category
}

// NewEngine creates a new failover Engine
func NewEngine(cfg *config.Config, metricMgr *routing.MetricManager, wifiMgr *wifi.WifiManager, prober *probe.Prober, notifiers ...notify.Notifier) *Engine {
	var n notify.Notifier
	if len(notifiers) > 0 && notifiers[0] != nil {
		n = notifiers[0]
	} else {
		n = notify.Discard{}
	}

	e := &Engine{
		cfg:         cfg,
		metricMgr:   metricMgr,
		wifiMgr:     wifiMgr,
		prober:      prober,
		notifier:    n,
		history:     history.NewTracker(""),
		mode:        modeFromConfig(cfg.GetMode()),
		activeLink:  LinkPrimary,
		startTime:   time.Now(),
		events:        make([]Event, 0, 100),
		maxEvents:     100,
		wifiSkipUntil: make(map[string]time.Time),
		nowFn:         time.Now,
		subscribers:   make(map[chan struct{}]struct{}),
	}

	if e.mode == ModeForceSecondary {
		e.activeLink = LinkSecondary
	}
	e.mode, e.activeLink = effectiveState(cfg, e.mode, e.activeLink)

	// Connect prober callback
	prober.SetOnCycleDone(func(stats map[string]*probe.InterfaceStats) {
		e.handleProbeCycle(stats)
	})

	e.addEvent("info", "System Initialized", fmt.Sprintf("TsundereRoute engine started in %s mode", e.mode))
	return e
}

func modeFromConfig(m string) Mode {
	switch Mode(m) {
	case ModeForcePrimary, ModeForceSecondary:
		return Mode(m)
	}
	return ModeAuto
}

// SetOnModeChange registers a callback invoked (outside the engine lock) after
// the user changes the routing mode, e.g. to persist it to disk.
func (e *Engine) SetOnModeChange(fn func(Mode)) {
	e.mu.Lock()
	defer e.mu.Unlock()
	e.onModeChange = fn
}

// Mode returns the current routing mode.
func (e *Engine) Mode() Mode {
	e.mu.RLock()
	defer e.mu.RUnlock()
	mode, _ := effectiveState(e.cfg.Clone(), e.mode, e.activeLink)
	return mode
}

// SetNotifier updates the engine's notifier
func (e *Engine) SetNotifier(n notify.Notifier) {
	e.mu.Lock()
	defer e.mu.Unlock()
	e.notifier = n
}

// SetHistory replaces the outage history tracker (e.g. with a disk-backed one).
func (e *Engine) SetHistory(h *history.Tracker) {
	e.mu.Lock()
	defer e.mu.Unlock()
	e.history = h
}

// HistorySnapshot returns the last days (1..30) of outage history along with the configured link names.
func (e *Engine) HistorySnapshot(days int) (entries []history.DayEntry, primaryName, secondaryName string) {
	cfg := e.cfg.Clone()
	e.mu.RLock()
	h := e.history
	e.mu.RUnlock()
	if h == nil {
		return nil, cfg.PrimaryAdapter, cfg.SecondaryAdapter
	}
	return h.Snapshot(days, cfg.PrimaryAdapter, cfg.SecondaryAdapter), cfg.PrimaryAdapter, cfg.SecondaryAdapter
}

// notificationQuote returns a line for a notification, "" when quotes are off.
func notificationQuote(cfg *config.Config, c i18n.Category) string {
	if !cfg.TsundereQuotes {
		return ""
	}
	return i18n.Quote(i18n.Resolve(cfg.Language), c, i18n.NextQuote(c))
}

func recoveredTexts(cfg *config.Config, lang, bodyKey, name string) (title, body string) {
	if cfg.TsundereQuotes {
		return i18n.T(lang, "notify.recovered.tsundere.title"), i18n.T(lang, "notify.recovered.tsundere.body")
	}
	return i18n.T(lang, "notify.recovered.title", name), i18n.T(lang, bodyKey, name)
}

func (e *Engine) canSendToastLocked(cfg *config.Config) bool {
	if !cfg.EnableWindowsToast || e.notifier == nil {
		return false
	}
	cooldown := time.Duration(cfg.ToastCooldownSec) * time.Second
	if cooldown <= 0 {
		return true
	}
	return time.Since(e.lastToastTime) >= cooldown
}

// ExecuteAction executes a manual failover action triggered by toast or API
func (e *Engine) ExecuteAction(cmd, ssid string) error {
	e.mu.Lock()
	defer e.mu.Unlock()

	cfg := e.cfg.Clone()
	action := strings.ToLower(cmd)
	if wifiOnly(cfg) && (action == "switch_secondary" || action == "switch_primary") {
		return ErrNoPrimary
	}
	switch action {
	case "switch_secondary":
		if e.activeLink != LinkSecondary && e.history != nil {
			e.history.RecordFailover(cfg.PrimaryAdapter)
		}
		e.activeLink = LinkSecondary
		e.pendingRecommendation = nil
		e.addEventLocked("warn", "Action Executed", "Switched active metric to Secondary (Wi-Fi) per user request")
		if e.metricMgr != nil && isElevated() {
			if err := e.metricMgr.ApplyPair(cfg.PrimaryAdapter, cfg.PrimaryInactiveMetric, cfg.SecondaryAdapter, cfg.SecondaryActiveMetric); err != nil {
				e.addEventLocked("error", "Metric Apply Error", fmt.Sprintf("Failed to apply secondary metric: %v", err))
			}
		}

	case "switch_primary":
		e.activeLink = LinkPrimary
		e.pendingRecommendation = nil
		e.addEventLocked("success", "Action Executed", "Restored active metric to Primary (Ethernet) per user request")
		if e.metricMgr != nil && isElevated() {
			if err := e.metricMgr.ApplyPair(cfg.PrimaryAdapter, cfg.PrimaryActiveMetric, cfg.SecondaryAdapter, cfg.SecondaryInactiveMetric); err != nil {
				e.addEventLocked("error", "Metric Restore Error", fmt.Sprintf("Failed to restore primary metric: %v", err))
			}
		}

	case "roam_wifi":
		target := ssid
		if target == "" && e.pendingRecommendation != nil && e.pendingRecommendation.Action == "roam_wifi" {
			target = e.pendingRecommendation.Target
		}
		if target == "" {
			return errors.New("no target SSID specified for roam_wifi")
		}
		e.roamingActive = true
		e.fallbackSSID = target
		e.lastWifiRoam = time.Now()
		e.pendingRecommendation = nil
		e.addEventLocked("warn", "Wi-Fi Roaming Executed", fmt.Sprintf("Connecting to Wi-Fi profile: %s per user action", target))
		if e.wifiMgr != nil {
			go func(t, iface string) {
				err := e.wifiMgr.Connect(t, "", iface)
				e.finishWifiConnect(t, iface, err)
			}(target, cfg.SecondaryAdapter)
		}

	case "ignore":
		e.pendingRecommendation = nil
		e.lastToastTime = time.Now()
		e.addEventLocked("info", "Recommendation Ignored", "Dismissed failover recommendation")

	default:
		return fmt.Errorf("unknown action command: %q", cmd)
	}

	e.notifySubscribersLocked()
	return nil
}

// Start initiates the engine and applies initial metrics
func (e *Engine) Start() {
	cfg := e.cfg.Clone()

	// Backup original metrics first
	if e.metricMgr != nil && !wifiOnly(cfg) {
		e.metricMgr.BackupOriginalMetrics(cfg.PrimaryAdapter, cfg.SecondaryAdapter)

		// Set initial priority if admin (a restored "force Wi-Fi" mode starts on Wi-Fi)
		if isElevated() {
			pm, sm := cfg.PrimaryActiveMetric, cfg.SecondaryInactiveMetric
			if e.mode == ModeForceSecondary {
				pm, sm = cfg.PrimaryInactiveMetric, cfg.SecondaryActiveMetric
			}
			if err := e.metricMgr.ApplyPair(
				cfg.PrimaryAdapter, pm,
				cfg.SecondaryAdapter, sm,
			); err != nil {
				e.addEventLocked("error", "Metric Initialization Error", fmt.Sprintf("Failed to apply initial metrics: %v", err))
			}
		}
	}

	e.prober.Start()
}

// Stop shuts down the engine and restores original metrics
func (e *Engine) Stop() {
	e.prober.Stop()
	e.mu.RLock()
	h := e.history
	e.mu.RUnlock()
	if h != nil {
		h.Close()
	}
	if e.metricMgr != nil {
		e.metricMgr.Restore()
	}
}

// Reconfigure re-applies the config after it was replaced as a whole, e.g.
// when another user's settings took effect: original metrics are restored for
// the old adapters, then the new mode and metrics are applied.
func (e *Engine) Reconfigure() {
	cfg := e.cfg.Clone()

	e.mu.Lock()
	defer e.mu.Unlock()

	e.mode = modeFromConfig(cfg.Mode)
	e.activeLink = LinkPrimary
	if e.mode == ModeForceSecondary {
		e.activeLink = LinkSecondary
	}
	e.mode, e.activeLink = effectiveState(cfg, e.mode, e.activeLink)
	e.pendingRecommendation = nil
	e.lastToastTime = time.Time{}
	e.resetDashboardQuote(false)
	e.roamingActive = false
	e.fallbackSSID = ""
	e.wifiSkipUntil = make(map[string]time.Time)
	e.addEventLocked("info", "Settings Loaded", fmt.Sprintf("Applied settings in %s mode", e.mode))

	if e.metricMgr != nil {
		e.metricMgr.Restore()
		if !wifiOnly(cfg) {
			e.metricMgr.BackupOriginalMetrics(cfg.PrimaryAdapter, cfg.SecondaryAdapter)
		}
		if !wifiOnly(cfg) && isElevated() {
			pm, sm := cfg.PrimaryActiveMetric, cfg.SecondaryInactiveMetric
			if e.mode == ModeForceSecondary {
				pm, sm = cfg.PrimaryInactiveMetric, cfg.SecondaryActiveMetric
			}
			if err := e.metricMgr.ApplyPair(cfg.PrimaryAdapter, pm, cfg.SecondaryAdapter, sm); err != nil {
				e.addEventLocked("error", "Metric Apply Error", fmt.Sprintf("Failed to apply metrics: %v", err))
			}
		}
	}
	e.notifySubscribersLocked()
}

// SetMode updates the engine mode ("auto", "force_primary", "force_secondary")
func (e *Engine) SetMode(m Mode) error {
	if err := e.setMode(m); err != nil {
		return err
	}
	e.cfg.SetMode(string(m))
	e.Summary() // tie a new auto-mode line to the state right after the switch
	e.mu.RLock()
	cb := e.onModeChange
	e.mu.RUnlock()
	if cb != nil {
		cb(m)
	}
	return nil
}

func (e *Engine) setMode(m Mode) error {
	e.mu.Lock()
	defer e.mu.Unlock()

	cfg := e.cfg.Clone()
	backToAuto := m == ModeAuto && e.mode != ModeAuto
	if wifiOnly(cfg) && (m == ModeForcePrimary || m == ModeForceSecondary) {
		return ErrNoPrimary
	}

	switch m {
	case ModeAuto:
		e.mode = ModeAuto
		e.addEventLocked("info", "Mode Changed", "Switched to Auto Failover mode")

	case ModeForcePrimary:
		e.mode = ModeForcePrimary
		e.activeLink = LinkPrimary
		e.addEventLocked("warn", "Manual Override", "Forced Primary (Ethernet) link active")
		if e.metricMgr != nil && isElevated() {
			if err := e.metricMgr.ApplyPair(cfg.PrimaryAdapter, cfg.PrimaryActiveMetric, cfg.SecondaryAdapter, cfg.SecondaryInactiveMetric); err != nil {
				e.addEventLocked("error", "Metric Override Error", fmt.Sprintf("Failed to force primary metric: %v", err))
			}
		}

	case ModeForceSecondary:
		e.mode = ModeForceSecondary
		e.activeLink = LinkSecondary
		e.addEventLocked("warn", "Manual Override", "Forced Secondary (Wi-Fi) link active")
		if e.metricMgr != nil && isElevated() {
			if err := e.metricMgr.ApplyPair(cfg.PrimaryAdapter, cfg.PrimaryInactiveMetric, cfg.SecondaryAdapter, cfg.SecondaryActiveMetric); err != nil {
				e.addEventLocked("error", "Metric Override Error", fmt.Sprintf("Failed to force secondary metric: %v", err))
			}
		}

	default:
		return fmt.Errorf("invalid mode: %s", m)
	}

	e.resetDashboardQuote(backToAuto && cfg.TsundereQuotes)
	e.notifySubscribersLocked()
	return nil
}

func (e *Engine) now() time.Time {
	if e.nowFn != nil {
		return e.nowFn()
	}
	return time.Now()
}

func (e *Engine) isWifiSkippedLocked(ssid string, now time.Time) bool {
	until, ok := e.wifiSkipUntil[ssid]
	if !ok {
		return false
	}
	if !now.Before(until) {
		delete(e.wifiSkipUntil, ssid)
		return false
	}
	return true
}

func (e *Engine) finishWifiConnect(ssid, iface string, err error) {
	if err != nil {
		e.handleWifiConnectFailure(ssid, err)
		return
	}
	if e.wifiMgr == nil {
		return
	}
	active := ""
	if cur, status, curErr := e.wifiMgr.GetCurrentSSID(iface); curErr == nil && status == "connected" {
		active = cur
	}
	e.mu.Lock()
	e.cachedActiveSSID = active
	e.notifySubscribersLocked()
	e.mu.Unlock()
}

func (e *Engine) handleWifiConnectFailure(ssid string, err error) {
	e.mu.Lock()
	defer e.mu.Unlock()
	if e.wifiSkipUntil == nil {
		e.wifiSkipUntil = make(map[string]time.Time)
	}
	e.wifiSkipUntil[ssid] = e.now().Add(wifiSkipDuration)
	if e.fallbackSSID == ssid {
		e.roamingActive = false
		e.fallbackSSID = ""
	}
	e.addEventLocked("warn", "Wi-Fi Roaming Failed", fmt.Sprintf("Failed to connect to %s: %v", ssid, err))
	e.notifySubscribersLocked()
}

type wifiCandidateParams struct {
	prioritySSIDs      []string
	currentSSID        string
	profiles           map[string]bool
	allowEmptyProfiles bool
	visible            map[string]wifi.VisibleNetwork
	visibilityKnown    bool
	minSignalPercent   int
	isSkipped          func(ssid string) bool
}

func selectWifiCandidate(p wifiCandidateParams) string {
	for _, ssid := range p.prioritySSIDs {
		if ssid == "" || ssid == p.currentSSID {
			continue
		}
		if p.isSkipped != nil && p.isSkipped(ssid) {
			continue
		}
		if p.visibilityKnown {
			net, ok := p.visible[ssid]
			if !ok || net.SignalPercent < p.minSignalPercent {
				continue
			}
			if !net.HasProfile && !p.profiles[ssid] {
				continue
			}
			return ssid
		}
		if (p.allowEmptyProfiles && len(p.profiles) == 0) || p.profiles[ssid] {
			return ssid
		}
	}
	return ""
}

func (e *Engine) wifiScanContext(iface string) (currentSSID string, profileSet map[string]bool, profErr error, visible map[string]wifi.VisibleNetwork, visibilityKnown bool) {
	ssid, status, err := e.wifiMgr.GetCurrentSSID(iface)
	if err == nil && status == "connected" {
		currentSSID = ssid
	}

	var profiles []string
	profiles, profErr = e.wifiMgr.ListProfiles()
	profileSet = make(map[string]bool, len(profiles))
	for _, p := range profiles {
		profileSet[p] = true
	}

	nets, scanErr := e.wifiMgr.ScanVisibleNetworks(iface)
	if scanErr == nil {
		visibilityKnown = true
		visible = make(map[string]wifi.VisibleNetwork, len(nets))
		for _, n := range nets {
			visible[n.SSID] = n
		}
	}
	return currentSSID, profileSet, profErr, visible, visibilityKnown
}

// TriggerFallbackWifi attempts to connect to configured fallback SSIDs (rate-limited to once per 30s)
func (e *Engine) TriggerFallbackWifi() {
	if e.wifiMgr == nil {
		return
	}

	e.mu.Lock()
	now := e.now()
	if !e.lastWifiTrigger.IsZero() && now.Sub(e.lastWifiTrigger) < 30*time.Second {
		e.mu.Unlock()
		return
	}
	e.lastWifiTrigger = now
	e.mu.Unlock()

	cfg := e.cfg.Clone()
	currentSSID, profileSet, profErr, visible, visibilityKnown := e.wifiScanContext(cfg.SecondaryAdapter)
	if profErr != nil && !visibilityKnown {
		e.addEvent("warn", "Wi-Fi Profile Scan Error", fmt.Sprintf("Could not list profiles: %v", profErr))
		return
	}

	e.mu.Lock()
	now = e.now()
	targetProfile := selectWifiCandidate(wifiCandidateParams{
		prioritySSIDs:    cfg.WifiPrioritySSIDs,
		currentSSID:      currentSSID,
		profiles:         profileSet,
		visible:          visible,
		visibilityKnown:  visibilityKnown,
		minSignalPercent: minRoamSignalPercent,
		isSkipped:        func(s string) bool { return e.isWifiSkippedLocked(s, now) },
	})
	e.mu.Unlock()

	if targetProfile == "" {
		return
	}

	e.addEvent("info", "Wi-Fi Hotspot Trigger", fmt.Sprintf("Connecting to fallback profile: %s", targetProfile))
	if err := e.wifiMgr.Connect(targetProfile, "", cfg.SecondaryAdapter); err != nil {
		e.handleWifiConnectFailure(targetProfile, err)
	} else {
		e.addEvent("success", "Wi-Fi Hotspot Connected", fmt.Sprintf("Triggered connection command for %s", targetProfile))
	}
}

func (e *Engine) checkWifiRoamingLocked(cfg *config.Config, sStat *probe.InterfaceStats) bool {
	if !cfg.AutoWifiRoaming || e.wifiMgr == nil {
		return false
	}

	now := e.now()
	cooldown := time.Duration(cfg.WifiRoamCooldownSec) * time.Second
	if cooldown <= 0 {
		cooldown = 30 * time.Second
	}
	if !e.lastWifiRoam.IsZero() && now.Sub(e.lastWifiRoam) < cooldown {
		return false
	}

	currentSSID, profileSet, _, visible, visibilityKnown := e.wifiScanContext(cfg.SecondaryAdapter)
	targetSSID := selectWifiCandidate(wifiCandidateParams{
		prioritySSIDs:      cfg.WifiPrioritySSIDs,
		currentSSID:        currentSSID,
		profiles:           profileSet,
		allowEmptyProfiles: true,
		visible:            visible,
		visibilityKnown:    visibilityKnown,
		minSignalPercent:   minRoamSignalPercent,
		isSkipped:          func(s string) bool { return e.isWifiSkippedLocked(s, now) },
	})

	if targetSSID == "" {
		return false
	}

	if cfg.FailoverPolicy == "ask_first" {
		if e.pendingRecommendation == nil || e.pendingRecommendation.Action != "roam_wifi" || e.pendingRecommendation.Target != targetSSID {
			e.pendingRecommendation = &Recommendation{
				Action:    "roam_wifi",
				Target:    targetSSID,
				Title:     "Wi-Fi Roaming Recommended",
				Message:   fmt.Sprintf("Current Wi-Fi is unresponsive. Hop to fallback SSID '%s'?", targetSSID),
				CreatedAt: now,
			}
			e.addEventLocked("warn", "Wi-Fi Roaming Recommended", fmt.Sprintf("Wi-Fi unresponsive. Recommended hopping to SSID: %s", targetSSID))

			if e.canSendToastLocked(cfg) {
				lang := i18n.Resolve(cfg.Language)
				e.lastToastTime = now
				_ = e.notifier.Notify(notify.Notification{
					Kind:         notify.KindWifiRoamAsk,
					Title:        i18n.T(lang, "notify.roam.title"),
					Body:         i18n.T(lang, "notify.roam.body", targetSSID),
					Action:       notify.ActionRoamWifi,
					ActionLabel:  i18n.T(lang, "notify.roam.switch"),
					DismissLabel: i18n.T(lang, "notify.ask.ignore"),
					SSID:         targetSSID,
				})
			}
		}
		return true
	}

	e.lastWifiRoam = now
	e.roamingActive = true
	e.fallbackSSID = targetSSID

	msg := fmt.Sprintf("Wi-Fi Roaming: Current Wi-Fi is unresponsive! Hopping to fallback SSID: %s!", targetSSID)
	e.addEventLocked("warn", "Wi-Fi Roaming", msg)

	go func(target, iface string) {
		err := e.wifiMgr.Connect(target, "", iface)
		e.finishWifiConnect(target, iface, err)
	}(targetSSID, cfg.SecondaryAdapter)

	return true
}

func (e *Engine) checkWifiFailbackLocked(cfg *config.Config) {
	if !cfg.AutoWifiRoaming || e.wifiMgr == nil || len(cfg.WifiPrioritySSIDs) == 0 {
		return
	}

	preferredSSID := cfg.WifiPrioritySSIDs[0]
	currentSSID, profileSet, _, visible, visibilityKnown := e.wifiScanContext(cfg.SecondaryAdapter)
	if currentSSID == preferredSSID {
		e.roamingActive = false
		e.fallbackSSID = ""
		return
	}

	// If we're on a fallback SSID (e.g. roamingActive is true or currentSSID != preferredSSID)
	if e.roamingActive || currentSSID != "" {
		now := e.now()
		cooldown := time.Duration(cfg.WifiRoamCooldownSec) * time.Second
		if cooldown <= 0 {
			cooldown = 30 * time.Second
		}
		if !e.lastWifiRoam.IsZero() && now.Sub(e.lastWifiRoam) < cooldown {
			return
		}

		target := selectWifiCandidate(wifiCandidateParams{
			prioritySSIDs:      cfg.WifiPrioritySSIDs[:1],
			currentSSID:        currentSSID,
			profiles:           profileSet,
			allowEmptyProfiles: true,
			visible:            visible,
			visibilityKnown:    visibilityKnown,
			minSignalPercent:   minFailbackSignalPercent,
			isSkipped:          func(s string) bool { return e.isWifiSkippedLocked(s, now) },
		})
		if target == "" {
			return
		}

		e.roamingActive = false
		e.fallbackSSID = ""
		e.lastWifiRoam = now

		msg := fmt.Sprintf("Primary connection restored. Reconnecting secondary Wi-Fi from '%s' back to preferred SSID '%s'",
			currentSSID, preferredSSID)
		e.addEventLocked("success", "Wi-Fi Failback", msg)

		go func(target, iface string) {
			err := e.wifiMgr.Connect(target, "", iface)
			e.finishWifiConnect(target, iface, err)
		}(preferredSSID, cfg.SecondaryAdapter)
	}
}

func (e *Engine) handleProbeCycle(stats map[string]*probe.InterfaceStats) {
	cfg := e.cfg.Clone()

	var activeSSID string
	if e.wifiMgr != nil {
		ssid, status, err := e.wifiMgr.GetCurrentSSID(cfg.SecondaryAdapter)
		if err == nil && status == "connected" {
			activeSSID = ssid
		}
	}

	e.mu.Lock()
	defer e.mu.Unlock()
	e.cachedActiveSSID = activeSSID

	pStat := stats[cfg.PrimaryAdapter]
	sStat := stats[cfg.SecondaryAdapter]

	if e.history != nil {
		if cfg.PrimaryAdapter != "" && pStat != nil {
			e.history.ObserveLink(cfg.PrimaryAdapter, pStat.State, probeFailed(pStat))
		}
		if cfg.SecondaryAdapter != "" && sStat != nil {
			e.history.ObserveLink(cfg.SecondaryAdapter, sStat.State, probeFailed(sStat))
		}
	}

	if wifiOnly(cfg) {
		e.handleWifiOnlyCycleLocked(cfg, sStat)
		return
	}

	if pStat == nil || sStat == nil {
		return
	}

	// In manual override mode, do not auto-switch metrics
	if e.mode != ModeAuto {
		e.notifySubscribersLocked()
		return
	}

	// Auto mode logic
	primaryIsDown := pStat.State == probe.StateDown || pStat.State == probe.StateDisconnected
	primaryIsHealthy := pStat.State == probe.StateHealthy
	secondaryIsUp := sStat.State == probe.StateHealthy || sStat.State == probe.StateDegraded

	// Monitor active Wi-Fi health for smart Wi-Fi to Wi-Fi roaming
	wiFiIsActive := e.activeLink == LinkSecondary || primaryIsDown
	if wiFiIsActive && wifiUnresponsive(cfg, sStat) {
		e.checkWifiRoamingLocked(cfg, sStat)
	}

	if primaryIsDown {
		if secondaryIsUp {
			if cfg.FailoverPolicy == "ask_first" {
				if e.activeLink != LinkSecondary {
					if e.pendingRecommendation == nil || e.pendingRecommendation.Action != "switch_secondary" {
						e.pendingRecommendation = &Recommendation{
							Action:    "switch_secondary",
							Target:    cfg.SecondaryAdapter,
							Title:     "Switch to Wi-Fi?",
							Message:   fmt.Sprintf("Primary (%s) is down! Recommend switching priority to Secondary (%s).", pStat.ConfiguredName, sStat.ConfiguredName),
							CreatedAt: time.Now(),
						}
						e.addEventLocked("warn", "Failover Recommended", fmt.Sprintf("Primary (%s) is down! Recommended: Switch to Secondary (%s)", pStat.ConfiguredName, sStat.ConfiguredName))

						if e.canSendToastLocked(cfg) {
							lang := i18n.Resolve(cfg.Language)
							e.lastToastTime = time.Now()
							title := i18n.T(lang, "notify.ask.title", pStat.ConfiguredName)
							body := i18n.T(lang, "notify.ask.body", sStat.ConfiguredName)
							if cfg.TsundereQuotes {
								title = i18n.T(lang, "notify.ask.tsundere.title")
								body = i18n.T(lang, "notify.ask.tsundere.body")
							}
							_ = e.notifier.Notify(notify.Notification{
								Kind:         notify.KindFailoverAsk,
								Title:        title,
								Body:         body,
								Action:       notify.ActionSwitchToSecondary,
								ActionLabel:  i18n.T(lang, "notify.ask.switch"),
								DismissLabel: i18n.T(lang, "notify.ask.ignore"),
							})
						}
					}
				}
			} else {
				// Failover condition: Primary is down, and Secondary is UP (auto mode)
				if e.activeLink != LinkSecondary {
					e.activeLink = LinkSecondary
					if e.history != nil {
						e.history.RecordFailover(cfg.PrimaryAdapter)
					}

					msg := fmt.Sprintf("Primary (%s) is %s and Secondary (%s) is %s. Switching active metric to Secondary",
						pStat.ConfiguredName, pStat.State, sStat.ConfiguredName, sStat.State)
					e.addEventLocked("warn", "Failover Engaged", msg)

					if e.metricMgr != nil && isElevated() {
						if err := e.metricMgr.ApplyPair(
							cfg.PrimaryAdapter, cfg.PrimaryInactiveMetric,
							cfg.SecondaryAdapter, cfg.SecondaryActiveMetric,
						); err != nil {
							e.addEventLocked("error", "Metric Apply Error", fmt.Sprintf("Failed to apply failover metrics: %v", err))
						}
					}

					if e.canSendToastLocked(cfg) {
						lang := i18n.Resolve(cfg.Language)
						e.lastToastTime = time.Now()
						_ = e.notifier.Notify(notify.Notification{
							Kind:  notify.KindFailover,
							Title: i18n.T(lang, "notify.failover.title", sStat.ConfiguredName),
							Body:  i18n.T(lang, "notify.failover.body", pStat.ConfiguredName, sStat.ConfiguredName),
							Quote: notificationQuote(cfg, i18n.QuoteFailover),
						})
					}
				}
			}
		} else {
			// Secondary is NOT up (DISCONNECTED or DOWN)
			if e.pendingRecommendation != nil && e.pendingRecommendation.Action == "switch_secondary" {
				e.pendingRecommendation = nil
			}
			// Do NOT switch metrics to dead secondary! Keep primary priority.
			if e.activeLink == LinkSecondary {
				e.activeLink = LinkPrimary
				if e.metricMgr != nil && isElevated() {
					if err := e.metricMgr.ApplyPair(
						cfg.PrimaryAdapter, cfg.PrimaryActiveMetric,
						cfg.SecondaryAdapter, cfg.SecondaryInactiveMetric,
					); err != nil {
						e.addEventLocked("error", "Metric Revert Error", fmt.Sprintf("Failed to revert metrics: %v", err))
					}
				}
			}

			if cfg.AutoConnectFallbackWifi && !cfg.AutoWifiRoaming {
				go e.TriggerFallbackWifi()
			}
		}
	} else if primaryIsHealthy && pStat.ConsecutiveSuccesses >= cfg.RecoveryThreshold {
		// Recovery condition: Primary is back and has reached recovery threshold
		if e.pendingRecommendation != nil && e.pendingRecommendation.Action == "switch_secondary" {
			e.pendingRecommendation = nil
		}

		if e.activeLink == LinkSecondary {
			if cfg.FailoverPolicy == "ask_first" {
				if e.pendingRecommendation == nil || e.pendingRecommendation.Action != "switch_primary" {
					e.pendingRecommendation = &Recommendation{
						Action:    "switch_primary",
						Target:    cfg.PrimaryAdapter,
						Title:     "Switch Back to Ethernet?",
						Message:   fmt.Sprintf("Primary (%s) has recovered! Recommend switching priority back to Primary.", pStat.ConfiguredName),
						CreatedAt: time.Now(),
					}
					e.addEventLocked("info", "Recovery Recommended", fmt.Sprintf("Primary (%s) has recovered. Recommended: Switch back to Primary", pStat.ConfiguredName))

					if cfg.NotifyOnRecovery && e.canSendToastLocked(cfg) {
						lang := i18n.Resolve(cfg.Language)
						e.lastToastTime = time.Now()
						title, body := recoveredTexts(cfg, lang, "notify.recover.ask.body", pStat.ConfiguredName)
						_ = e.notifier.Notify(notify.Notification{
							Kind:         notify.KindRecoveredAsk,
							Title:        title,
							Body:         body,
							Quote:        notificationQuote(cfg, i18n.QuoteRecovery),
							Action:       notify.ActionSwitchToPrimary,
							ActionLabel:  i18n.T(lang, "notify.recover.switch"),
							DismissLabel: i18n.T(lang, "notify.ask.ignore"),
						})
					}
				}
			} else {
				e.activeLink = LinkPrimary

				msg := fmt.Sprintf("Primary (%s) has recovered (%d consecutive probes ok). Restoring priority to Primary",
					pStat.ConfiguredName, pStat.ConsecutiveSuccesses)
				e.addEventLocked("success", "Failback Restored", msg)

				if e.metricMgr != nil && isElevated() {
					if err := e.metricMgr.ApplyPair(
						cfg.PrimaryAdapter, cfg.PrimaryActiveMetric,
						cfg.SecondaryAdapter, cfg.SecondaryInactiveMetric,
					); err != nil {
						e.addEventLocked("error", "Metric Restore Error", fmt.Sprintf("Failed to restore primary metrics: %v", err))
					}
				}

				if cfg.NotifyOnRecovery && e.canSendToastLocked(cfg) {
					lang := i18n.Resolve(cfg.Language)
					e.lastToastTime = time.Now()
					title, body := recoveredTexts(cfg, lang, "notify.recovered.body", pStat.ConfiguredName)
					_ = e.notifier.Notify(notify.Notification{
						Kind:  notify.KindRecovered,
						Title: title,
						Body:  body,
						Quote: notificationQuote(cfg, i18n.QuoteRecovery),
					})
				}
			}
		}

		// Auto-failback check for Wi-Fi roaming
		e.checkWifiFailbackLocked(cfg)
	}

	e.notifySubscribersLocked()
}

func wifiUnresponsive(cfg *config.Config, sStat *probe.InterfaceStats) bool {
	thresh := cfg.WifiFailoverThreshold
	if thresh <= 0 {
		thresh = 3
	}
	return sStat.State == probe.StateDown ||
		sStat.State == probe.StateDisconnected ||
		sStat.PacketLoss >= 80.0 ||
		sStat.ConsecutiveFailures >= thresh
}

// handleWifiOnlyCycleLocked keeps Wi-Fi roaming and auto-connect running when
// there is no primary adapter: no failover, metric changes or failover toasts.
func (e *Engine) handleWifiOnlyCycleLocked(cfg *config.Config, sStat *probe.InterfaceStats) {
	e.activeLink = LinkSecondary
	if r := e.pendingRecommendation; r != nil && r.Action != "roam_wifi" {
		e.pendingRecommendation = nil
	}
	if sStat == nil {
		return
	}
	if wifiUnresponsive(cfg, sStat) {
		e.checkWifiRoamingLocked(cfg, sStat)
	}
	up := sStat.State == probe.StateHealthy || sStat.State == probe.StateDegraded
	if !up && cfg.AutoConnectFallbackWifi && !cfg.AutoWifiRoaming {
		go e.TriggerFallbackWifi()
	}
	e.notifySubscribersLocked()
}

func probeFailed(st *probe.InterfaceStats) bool {
	if st == nil {
		return false
	}
	if st.ConsecutiveFailures > 0 {
		return true
	}
	return len(st.History) > 0 && !st.History[len(st.History)-1].Success
}

func (e *Engine) addEvent(level, title, message string) {
	e.mu.Lock()
	defer e.mu.Unlock()
	e.addEventLocked(level, title, message)
	e.notifySubscribersLocked()
}

func (e *Engine) addEventLocked(level, title, message string) {
	id := atomic.AddInt64(&e.eventSeq, 1)
	ev := Event{
		ID:        id,
		Timestamp: time.Now(),
		Level:     level,
		Title:     title,
		Message:   message,
	}

	e.events = append(e.events, ev)
	if len(e.events) > e.maxEvents {
		e.events = e.events[len(e.events)-e.maxEvents:]
	}
}

// ClearEvents clears the event history
func (e *Engine) ClearEvents() {
	e.mu.Lock()
	defer e.mu.Unlock()
	e.events = make([]Event, 0, e.maxEvents)
	e.notifySubscribersLocked()
}

// Subscribe returns a channel that signals when state updates
func (e *Engine) Subscribe() chan struct{} {
	e.mu.Lock()
	defer e.mu.Unlock()

	ch := make(chan struct{}, 1)
	e.subscribers[ch] = struct{}{}
	return ch
}

// Unsubscribe removes a notification channel
func (e *Engine) Unsubscribe(ch chan struct{}) {
	e.mu.Lock()
	defer e.mu.Unlock()

	delete(e.subscribers, ch)
	close(ch)
}

func (e *Engine) notifySubscribersLocked() {
	for ch := range e.subscribers {
		select {
		case ch <- struct{}{}:
		default:
		}
	}
}

// EngineStatus is returned by the status API
type EngineStatus struct {
	Mode                  Mode                    `json:"mode"`
	ActiveLink            ActiveLink              `json:"active_link"`
	FailoverPolicy        string                  `json:"failover_policy"`
	PendingRecommendation *Recommendation         `json:"pending_recommendation,omitempty"`
	TsundereQuote         string                  `json:"tsundere_quote"`
	IsAdmin               bool                    `json:"is_admin"`
	UptimeSeconds         uint64                  `json:"uptime_seconds"`
	Primary               *probe.InterfaceStats   `json:"primary"`
	Secondary             *probe.InterfaceStats   `json:"secondary"`
	WifiCurrentSSID       string                  `json:"wifi_current_ssid"`
	WifiSSIDStatus        string                  `json:"wifi_ssid_status"` // "connected" | "disconnected" | "unknown"
	WifiProfiles          []string                `json:"wifi_profiles"`
	WifiRoamingActive     bool                    `json:"wifi_roaming_active"`
	WifiRoamingStatus     string                  `json:"wifi_roaming_status"` // "primary" | "roaming" | "disabled" | "idle"
	WifiPreferredSSID     string                  `json:"wifi_preferred_ssid"`
	AutoWifiRoaming       bool                    `json:"auto_wifi_roaming"`
	WifiPrioritySSIDs     []string                `json:"wifi_priority_ssids"`
	RecentEvents          []Event                 `json:"recent_events"`
	InterfacesSystem      []routing.InterfaceInfo `json:"interfaces_system"`
}

// GetStatus assembles complete system snapshot
func (e *Engine) GetStatus() EngineStatus {
	e.mu.RLock()
	mode := e.mode
	activeLink := e.activeLink
	uptime := uint64(time.Since(e.startTime).Seconds())
	events := append([]Event(nil), e.events...)
	roamingActive := e.roamingActive
	var pendingRec *Recommendation
	if e.pendingRecommendation != nil {
		recCopy := *e.pendingRecommendation
		pendingRec = &recCopy
	}
	cfg := e.cfg.Clone()
	e.mu.RUnlock()
	mode, activeLink = effectiveState(cfg, mode, activeLink)

	pStat := e.prober.GetStats(cfg.PrimaryAdapter)
	sStat := e.prober.GetStats(cfg.SecondaryAdapter)

	var currentSSID string
	var ssidStatus string = "disconnected"
	var profiles []string
	if e.wifiMgr != nil {
		currentSSID, ssidStatus, _ = e.wifiMgr.GetCurrentSSID(cfg.SecondaryAdapter)
		profiles, _ = e.wifiMgr.ListProfiles()
	}

	preferredSSID := ""
	if len(cfg.WifiPrioritySSIDs) > 0 {
		preferredSSID = cfg.WifiPrioritySSIDs[0]
	}

	roamingStatus := "idle"
	if !cfg.AutoWifiRoaming {
		roamingStatus = "disabled"
	} else if currentSSID != "" && preferredSSID != "" {
		if currentSSID == preferredSSID {
			roamingStatus = "primary"
			roamingActive = false
		} else {
			roamingStatus = "roaming"
			roamingActive = true
		}
	} else if roamingActive {
		roamingStatus = "roaming"
	}

	sysIfaces, _ := routing.GetAllInterfaces()

	return EngineStatus{
		Mode:                  mode,
		ActiveLink:            activeLink,
		FailoverPolicy:        cfg.FailoverPolicy,
		PendingRecommendation: pendingRec,
		TsundereQuote:         e.Summary().Quote,
		IsAdmin:               isElevated(),
		UptimeSeconds:         uptime,
		Primary:               pStat,
		Secondary:             sStat,
		WifiCurrentSSID:       currentSSID,
		WifiSSIDStatus:        ssidStatus,
		WifiProfiles:          profiles,
		WifiRoamingActive:     roamingActive,
		WifiRoamingStatus:     roamingStatus,
		WifiPreferredSSID:     preferredSSID,
		AutoWifiRoaming:       cfg.AutoWifiRoaming,
		WifiPrioritySSIDs:     cfg.WifiPrioritySSIDs,
		RecentEvents:          events,
		InterfacesSystem:      sysIfaces,
	}
}

// Summary is a cheap snapshot for the tray icon and native UI (no Wi-Fi or interface queries).
type Summary struct {
	Mode           Mode             `json:"mode"`
	ActiveLink     ActiveLink       `json:"active_link"`
	FailoverPolicy string           `json:"failover_policy"`
	PrimaryName    string           `json:"primary_name"`
	SecondaryName  string           `json:"secondary_name"`
	PrimaryState   probe.ProbeState `json:"primary_state"`
	SecondaryState probe.ProbeState `json:"secondary_state"`
	// LatencyMs is the latest probe latency of the link currently carrying traffic (0 if unknown).
	LatencyMs  float64 `json:"latency_ms"`
	Pending    bool    `json:"pending"`
	ActiveSSID string  `json:"active_ssid"`
	// WifiOnly means no primary adapter is configured; primary_name and primary_state are "".
	WifiOnly bool `json:"wifi_only,omitempty"`
	// Quote is the Dashboard line for the current state ("" when quotes are off).
	Quote string `json:"quote"`
}

// Summary returns a lightweight status snapshot.
func (e *Engine) Summary() Summary {
	e.mu.RLock()
	defer e.mu.RUnlock()
	cfg := e.cfg.Clone()
	sum := Summary{
		Pending:  e.pendingRecommendation != nil,
		WifiOnly: wifiOnly(cfg),
	}
	sum.Mode, sum.ActiveLink = effectiveState(cfg, e.mode, e.activeLink)
	if sum.ActiveLink == LinkSecondary {
		sum.ActiveSSID = e.cachedActiveSSID
	}

	sum.FailoverPolicy = cfg.FailoverPolicy
	sum.PrimaryName = cfg.PrimaryAdapter
	sum.SecondaryName = cfg.SecondaryAdapter
	if e.prober != nil {
		if p := e.prober.GetStats(cfg.PrimaryAdapter); p != nil {
			sum.PrimaryState = p.State
			if sum.ActiveLink == LinkPrimary {
				sum.LatencyMs = p.LatencyMs
			}
		}
		if s := e.prober.GetStats(cfg.SecondaryAdapter); s != nil {
			sum.SecondaryState = s.State
			if sum.ActiveLink == LinkSecondary {
				sum.LatencyMs = s.LatencyMs
			}
		}
	}
	sum.Quote = e.dashboardQuote(cfg, stateCategory(sum))
	return sum
}

// stateCategory picks the quote category that describes sum ("" while unknown).
func stateCategory(sum Summary) i18n.Category {
	down := func(s probe.ProbeState) bool { return s == probe.StateDown || s == probe.StateDisconnected }
	if down(sum.PrimaryState) && down(sum.SecondaryState) {
		return i18n.QuoteBothDown
	}
	switch sum.Mode {
	case ModeForcePrimary:
		return i18n.QuoteForcePrimary
	case ModeForceSecondary:
		return i18n.QuoteForceSecondary
	}
	active := sum.PrimaryState
	if sum.ActiveLink == LinkSecondary {
		active = sum.SecondaryState
	}
	switch {
	case active == probe.StateHealthy:
		return i18n.QuoteHealthy
	case active == probe.StateDegraded || down(active):
		return i18n.QuoteDegraded
	}
	return ""
}

// resetDashboardQuote drops the current line; with autoMode the next one is an
// auto-mode line that stays until the state category changes.
func (e *Engine) resetDashboardQuote(autoMode bool) {
	e.quoteMu.Lock()
	defer e.quoteMu.Unlock()
	e.quoteState, e.quoteCategory, e.autoQuoteNew = "", "", autoMode
	if autoMode {
		e.quoteCategory, e.quoteIndex = i18n.QuoteAutoMode, i18n.NextQuote(i18n.QuoteAutoMode)
	}
}

// dashboardQuote keeps the same line until the state category changes.
func (e *Engine) dashboardQuote(cfg *config.Config, c i18n.Category) string {
	if !cfg.TsundereQuotes || c == "" {
		return ""
	}
	e.quoteMu.Lock()
	defer e.quoteMu.Unlock()
	switch {
	case e.autoQuoteNew:
		e.autoQuoteNew, e.quoteState = false, c
	case c != e.quoteState:
		e.quoteState, e.quoteCategory, e.quoteIndex = c, c, i18n.NextQuote(c)
	}
	return i18n.Quote(i18n.Resolve(cfg.Language), e.quoteCategory, e.quoteIndex)
}
