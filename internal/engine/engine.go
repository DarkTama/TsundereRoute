package engine

import (
	"fmt"
	"math/rand"
	"sync"
	"sync/atomic"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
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
)

// ActiveLink represents which link is currently active
type ActiveLink string

const (
	LinkPrimary   ActiveLink = "primary"
	LinkSecondary ActiveLink = "secondary"
	LinkNone      ActiveLink = "none"
)

// Event represents a system or failover event
type Event struct {
	ID        int64     `json:"id"`
	Timestamp time.Time `json:"timestamp"`
	Level     string    `json:"level"` // "info", "success", "warn", "error", "tsundere"
	Title     string    `json:"title"`
	Message   string    `json:"message"`
	Quote     string    `json:"quote"`
}

// Engine coordinates prober, routing manager, and wifi failover logic
type Engine struct {
	mu           sync.RWMutex
	cfg          *config.Config
	metricMgr    *routing.MetricManager
	wifiMgr      *wifi.WifiManager
	prober       *probe.Prober

	mode         Mode
	activeLink   ActiveLink
	currentQuote string
	startTime    time.Time
	eventSeq     int64
	events       []Event
	maxEvents    int

	lastWifiTrigger time.Time

	subscribers  map[chan struct{}]struct{}
}

// Tsundere quote catalogs
var (
	failoverQuotes = []string{
		"I-it's not like I wanted to use Wi-Fi, Ethernet just dropped! Don't get the wrong idea, b-baka!",
		"Ethernet is ghosting me... f-fine, I guess your silly hotspot will have to do! But only because I have no choice!",
		"Hmph! Secondary connection engaged. It's not because I like your Wi-Fi, it's just keeping your packets alive!",
		"Cable disconnected?! S-seriously?! Don't blame me if your ping goes up on Wi-Fi!",
		"Fine! I'll route over wireless for now! But Ethernet better come back soon or I'll be really mad!",
	}

	recoveryQuotes = []string{
		"Tch, Ethernet finally came back. Not that I was waiting for it or anything!",
		"B-baka! Ethernet is back online. Switching back now, don't dare think I enjoyed the Wi-Fi!",
		"About time! Real cables are so much better anyway... not that Wi-Fi was bad or anything...",
		"Ethernet restored! You should thank me for keeping your streams from buffering, hmph!",
		"Back to the primary connection. Everything is as it should be, dummy!",
	}

	forcePrimaryQuotes = []string{
		"Fine! Force Ethernet it is! Stop bossing me around, baka!",
		"Forced primary link active. If the cable is unplugged, that's your own fault!",
		"You want Ethernet so badly? Here, take it! Don't come crying to me if packets drop!",
	}

	forceSecondaryQuotes = []string{
		"You forced Wi-Fi?! D-do you even know what you're doing, dummy?!",
		"Secondary link forced! I-if that's what you really want, I won't stop you!",
		"Wi-Fi locked. It's not like I wanted you to pick it anyway...",
	}

	autoModeQuotes = []string{
		"Auto failover resumed. Just leave it to me, you clumsy user!",
		"Back to auto mode! I'll watch the lines, so don't you worry your little head!",
		"Fine, I'll take care of the routing myself. You'd probably mess it up anyway!",
	}

	bothDownQuotes = []string{
		"E-everything is down?! What did you do, idiot?! I can't reach anything!",
		"No Ethernet AND no Wi-Fi?! Are you trying to make me cry?! Fix your connection right now!",
		"Total packet blackout! I-it's so quiet... where did all your traffic go?!",
	}

	healthyQuotes = []string{
		"Everything is running smoothly... N-not because I tried hard for you or anything!",
		"Connection stable. Don't look at me like that, I'm just doing my job!",
		"Packets routed cleanly. You better be grateful, baka!",
		"0% packet loss! See? I'm completely reliable when you don't mess things up!",
	}

	degradedQuotes = []string{
		"Ugh, latency is spiking! The connection is being so stubborn today!",
		"Packets are dropping! D-don't look at me, it's the ISP's fault!",
		"Tch, the line is getting messy. Hang on, I'm watching it closely!",
	}
)

func randomQuote(list []string) string {
	if len(list) == 0 {
		return "H-hmph!"
	}
	return list[rand.Intn(len(list))]
}

// NewEngine creates a new failover Engine
func NewEngine(cfg *config.Config, metricMgr *routing.MetricManager, wifiMgr *wifi.WifiManager, prober *probe.Prober) *Engine {
	e := &Engine{
		cfg:          cfg,
		metricMgr:    metricMgr,
		wifiMgr:      wifiMgr,
		prober:       prober,
		mode:         ModeAuto,
		activeLink:   LinkPrimary,
		currentQuote: "TsundereRoute initialized! I-it's not like I'm doing this for your sake or anything!",
		startTime:    time.Now(),
		events:       make([]Event, 0, 100),
		maxEvents:    100,
		subscribers:  make(map[chan struct{}]struct{}),
	}

	// Connect prober callback
	prober.SetOnCycleDone(func(stats map[string]*probe.InterfaceStats) {
		e.handleProbeCycle(stats)
	})

	e.addEvent("info", "System Initialized", "TsundereRoute engine started in Auto mode", e.currentQuote)
	return e
}

// Start initiates the engine and applies initial metrics
func (e *Engine) Start() {
	cfg := e.cfg.Clone()

	// Backup original metrics first
	if e.metricMgr != nil {
		e.metricMgr.BackupOriginalMetrics(cfg.PrimaryAdapter, cfg.SecondaryAdapter)

		// Set initial primary priority if admin
		if routing.IsElevated() {
			if err := e.metricMgr.ApplyPair(
				cfg.PrimaryAdapter, cfg.PrimaryActiveMetric,
				cfg.SecondaryAdapter, cfg.SecondaryInactiveMetric,
			); err != nil {
				e.addEventLocked("error", "Metric Initialization Error", fmt.Sprintf("Failed to apply initial metrics: %v", err), "")
			}
		}
	}

	e.prober.Start()
}

// Stop shuts down the engine and restores original metrics
func (e *Engine) Stop() {
	e.prober.Stop()
	if e.metricMgr != nil {
		e.metricMgr.Restore()
	}
}

// SetMode updates the engine mode ("auto", "force_primary", "force_secondary")
func (e *Engine) SetMode(m Mode) error {
	e.mu.Lock()
	defer e.mu.Unlock()

	cfg := e.cfg.Clone()
	var quote string

	switch m {
	case ModeAuto:
		e.mode = ModeAuto
		quote = randomQuote(autoModeQuotes)
		e.currentQuote = quote
		e.addEventLocked("info", "Mode Changed", "Switched to Auto Failover mode", quote)

	case ModeForcePrimary:
		e.mode = ModeForcePrimary
		e.activeLink = LinkPrimary
		quote = randomQuote(forcePrimaryQuotes)
		e.currentQuote = quote
		e.addEventLocked("warn", "Manual Override", "Forced Primary (Ethernet) link active", quote)
		if e.metricMgr != nil && routing.IsElevated() {
			if err := e.metricMgr.ApplyPair(cfg.PrimaryAdapter, cfg.PrimaryActiveMetric, cfg.SecondaryAdapter, cfg.SecondaryInactiveMetric); err != nil {
				e.addEventLocked("error", "Metric Override Error", fmt.Sprintf("Failed to force primary metric: %v", err), "")
			}
		}

	case ModeForceSecondary:
		e.mode = ModeForceSecondary
		e.activeLink = LinkSecondary
		quote = randomQuote(forceSecondaryQuotes)
		e.currentQuote = quote
		e.addEventLocked("warn", "Manual Override", "Forced Secondary (Wi-Fi) link active", quote)
		if e.metricMgr != nil && routing.IsElevated() {
			if err := e.metricMgr.ApplyPair(cfg.PrimaryAdapter, cfg.PrimaryInactiveMetric, cfg.SecondaryAdapter, cfg.SecondaryActiveMetric); err != nil {
				e.addEventLocked("error", "Metric Override Error", fmt.Sprintf("Failed to force secondary metric: %v", err), "")
			}
		}

	default:
		return fmt.Errorf("invalid mode: %s", m)
	}

	e.notifySubscribersLocked()
	return nil
}

// TriggerFallbackWifi attempts to connect to configured fallback SSIDs (rate-limited to once per 30s)
func (e *Engine) TriggerFallbackWifi() {
	if e.wifiMgr == nil {
		return
	}

	e.mu.Lock()
	if time.Since(e.lastWifiTrigger) < 30*time.Second {
		e.mu.Unlock()
		return
	}
	e.lastWifiTrigger = time.Now()
	e.mu.Unlock()

	cfg := e.cfg.Clone()
	profiles, err := e.wifiMgr.ListProfiles()
	if err != nil {
		e.addEvent("warn", "Wi-Fi Profile Scan Error", fmt.Sprintf("Could not list profiles: %v", err), "")
		return
	}

	profileSet := make(map[string]bool)
	for _, p := range profiles {
		profileSet[p] = true
	}

	var targetProfile string
	for _, ssid := range cfg.FallbackSSIDs {
		if profileSet[ssid] {
			targetProfile = ssid
			break
		}
	}

	if targetProfile == "" {
		return
	}

	e.addEvent("info", "Wi-Fi Hotspot Trigger", fmt.Sprintf("Connecting to fallback profile: %s", targetProfile), "I'll try connecting to this hotspot, but don't get used to it!")
	if err := e.wifiMgr.Connect(targetProfile, "", cfg.SecondaryAdapter); err != nil {
		e.addEvent("warn", "Wi-Fi Hotspot Failed", fmt.Sprintf("Failed to connect to %s: %v", targetProfile, err), "Tch, couldn't connect to that hotspot!")
	} else {
		e.addEvent("success", "Wi-Fi Hotspot Connected", fmt.Sprintf("Triggered connection command for %s", targetProfile), "Connecting now...")
	}
}

func (e *Engine) handleProbeCycle(stats map[string]*probe.InterfaceStats) {
	e.mu.Lock()
	defer e.mu.Unlock()

	cfg := e.cfg.Clone()
	pStat := stats[cfg.PrimaryAdapter]
	sStat := stats[cfg.SecondaryAdapter]

	if pStat == nil || sStat == nil {
		return
	}

	// If in manual override mode, do not auto-switch metrics, but update quotes/events if everything is down
	if e.mode != ModeAuto {
		if (pStat.State == probe.StateDown || pStat.State == probe.StateDisconnected) &&
			(sStat.State == probe.StateDown || sStat.State == probe.StateDisconnected) {
			e.currentQuote = randomQuote(bothDownQuotes)
		}
		e.notifySubscribersLocked()
		return
	}

	// Auto mode logic
	primaryIsDown := pStat.State == probe.StateDown || pStat.State == probe.StateDisconnected
	primaryIsHealthy := pStat.State == probe.StateHealthy
	secondaryIsUp := sStat.State == probe.StateHealthy || sStat.State == probe.StateDegraded

	if primaryIsDown {
		if secondaryIsUp {
			// Failover condition: Primary is down, and Secondary is UP
			if e.activeLink != LinkSecondary {
				quote := randomQuote(failoverQuotes)
				e.currentQuote = quote
				e.activeLink = LinkSecondary

				msg := fmt.Sprintf("Primary (%s) is %s and Secondary (%s) is %s. Switching active metric to Secondary",
					pStat.ConfiguredName, pStat.State, sStat.ConfiguredName, sStat.State)
				e.addEventLocked("warn", "Failover Engaged", msg, quote)

				if e.metricMgr != nil && routing.IsElevated() {
					if err := e.metricMgr.ApplyPair(
						cfg.PrimaryAdapter, cfg.PrimaryInactiveMetric,
						cfg.SecondaryAdapter, cfg.SecondaryActiveMetric,
					); err != nil {
						e.addEventLocked("error", "Metric Apply Error", fmt.Sprintf("Failed to apply failover metrics: %v", err), "")
					}
				}
			}
		} else {
			// Secondary is NOT up (DISCONNECTED or DOWN)
			// Do NOT switch metrics to dead secondary! Keep primary priority.
			if e.activeLink == LinkSecondary {
				e.activeLink = LinkPrimary
				if e.metricMgr != nil && routing.IsElevated() {
					if err := e.metricMgr.ApplyPair(
						cfg.PrimaryAdapter, cfg.PrimaryActiveMetric,
						cfg.SecondaryAdapter, cfg.SecondaryInactiveMetric,
					); err != nil {
						e.addEventLocked("error", "Metric Revert Error", fmt.Sprintf("Failed to revert metrics: %v", err), "")
					}
				}
			}

			e.currentQuote = randomQuote(bothDownQuotes)

			if cfg.AutoConnectFallbackWifi {
				go e.TriggerFallbackWifi()
			}
		}
	} else if primaryIsHealthy && pStat.ConsecutiveSuccesses >= cfg.RecoveryThreshold {
		// Recovery condition: Primary is back and has reached recovery threshold
		if e.activeLink == LinkSecondary {
			quote := randomQuote(recoveryQuotes)
			e.currentQuote = quote
			e.activeLink = LinkPrimary

			msg := fmt.Sprintf("Primary (%s) has recovered (%d consecutive probes ok). Restoring priority to Primary",
				pStat.ConfiguredName, pStat.ConsecutiveSuccesses)
			e.addEventLocked("success", "Failback Restored", msg, quote)

			if e.metricMgr != nil && routing.IsElevated() {
				if err := e.metricMgr.ApplyPair(
					cfg.PrimaryAdapter, cfg.PrimaryActiveMetric,
					cfg.SecondaryAdapter, cfg.SecondaryInactiveMetric,
				); err != nil {
					e.addEventLocked("error", "Metric Restore Error", fmt.Sprintf("Failed to restore primary metrics: %v", err), "")
				}
			}
		} else {
			if rand.Intn(15) == 0 {
				e.currentQuote = randomQuote(healthyQuotes)
			}
		}
	} else if (pStat.State == probe.StateDown || pStat.State == probe.StateDisconnected) &&
		(sStat.State == probe.StateDown || sStat.State == probe.StateDisconnected) {
		e.currentQuote = randomQuote(bothDownQuotes)
	} else if e.activeLink == LinkPrimary && pStat.State == probe.StateDegraded {
		e.currentQuote = randomQuote(degradedQuotes)
	}

	e.notifySubscribersLocked()
}

func (e *Engine) addEvent(level, title, message, quote string) {
	e.mu.Lock()
	defer e.mu.Unlock()
	e.addEventLocked(level, title, message, quote)
	e.notifySubscribersLocked()
}

func (e *Engine) addEventLocked(level, title, message, quote string) {
	id := atomic.AddInt64(&e.eventSeq, 1)
	ev := Event{
		ID:        id,
		Timestamp: time.Now(),
		Level:     level,
		Title:     title,
		Message:   message,
		Quote:     quote,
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
	Mode             Mode                           `json:"mode"`
	ActiveLink       ActiveLink                     `json:"active_link"`
	TsundereQuote    string                         `json:"tsundere_quote"`
	IsAdmin          bool                           `json:"is_admin"`
	UptimeSeconds    uint64                         `json:"uptime_seconds"`
	Primary          *probe.InterfaceStats          `json:"primary"`
	Secondary        *probe.InterfaceStats          `json:"secondary"`
	WifiCurrentSSID  string                         `json:"wifi_current_ssid"`
	WifiSSIDStatus   string                         `json:"wifi_ssid_status"` // "connected" | "disconnected" | "unknown"
	WifiProfiles     []string                       `json:"wifi_profiles"`
	RecentEvents     []Event                        `json:"recent_events"`
	InterfacesSystem []routing.InterfaceInfo        `json:"interfaces_system"`
}

// GetStatus assembles complete system snapshot
func (e *Engine) GetStatus() EngineStatus {
	e.mu.RLock()
	mode := e.mode
	activeLink := e.activeLink
	quote := e.currentQuote
	uptime := uint64(time.Since(e.startTime).Seconds())
	events := append([]Event(nil), e.events...)
	cfg := e.cfg.Clone()
	e.mu.RUnlock()

	pStat := e.prober.GetStats(cfg.PrimaryAdapter)
	sStat := e.prober.GetStats(cfg.SecondaryAdapter)

	var currentSSID string
	var ssidStatus string = "disconnected"
	var profiles []string
	if e.wifiMgr != nil {
		currentSSID, ssidStatus, _ = e.wifiMgr.GetCurrentSSID(cfg.SecondaryAdapter)
		profiles, _ = e.wifiMgr.ListProfiles()
	}

	sysIfaces, _ := routing.GetAllInterfaces()

	return EngineStatus{
		Mode:             mode,
		ActiveLink:       activeLink,
		TsundereQuote:    quote,
		IsAdmin:          routing.IsElevated(),
		UptimeSeconds:    uptime,
		Primary:          pStat,
		Secondary:        sStat,
		WifiCurrentSSID:  currentSSID,
		WifiSSIDStatus:   ssidStatus,
		WifiProfiles:     profiles,
		RecentEvents:     events,
		InterfacesSystem: sysIfaces,
	}
}
