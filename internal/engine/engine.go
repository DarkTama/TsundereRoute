package engine

import (
	"errors"
	"fmt"
	"math/rand"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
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

	mode                  Mode
	activeLink            ActiveLink
	pendingRecommendation *Recommendation
	lastToastTime         time.Time
	currentQuote          string
	startTime             time.Time
	eventSeq              int64
	events                []Event
	maxEvents             int

	lastWifiTrigger  time.Time
	lastWifiRoam     time.Time
	roamingActive    bool
	fallbackSSID     string
	cachedActiveSSID string

	subscribers  map[chan struct{}]struct{}
	onModeChange func(Mode)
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
func NewEngine(cfg *config.Config, metricMgr *routing.MetricManager, wifiMgr *wifi.WifiManager, prober *probe.Prober, notifiers ...notify.Notifier) *Engine {
	var n notify.Notifier
	if len(notifiers) > 0 && notifiers[0] != nil {
		n = notifiers[0]
	} else {
		n = notify.Discard{}
	}

	e := &Engine{
		cfg:          cfg,
		metricMgr:    metricMgr,
		wifiMgr:      wifiMgr,
		prober:       prober,
		notifier:     n,
		mode:         modeFromConfig(cfg.GetMode()),
		activeLink:   LinkPrimary,
		currentQuote: "TsundereRoute initialized! I-it's not like I'm doing this for your sake or anything!",
		startTime:    time.Now(),
		events:       make([]Event, 0, 100),
		maxEvents:    100,
		subscribers:  make(map[chan struct{}]struct{}),
	}

	if e.mode == ModeForceSecondary {
		e.activeLink = LinkSecondary
	}

	// Connect prober callback
	prober.SetOnCycleDone(func(stats map[string]*probe.InterfaceStats) {
		e.handleProbeCycle(stats)
	})

	e.addEvent("info", "System Initialized", fmt.Sprintf("TsundereRoute engine started in %s mode", e.mode), e.currentQuote)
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
	return e.mode
}

// SetNotifier updates the engine's notifier
func (e *Engine) SetNotifier(n notify.Notifier) {
	e.mu.Lock()
	defer e.mu.Unlock()
	e.notifier = n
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
	switch strings.ToLower(cmd) {
	case "switch_secondary":
		e.activeLink = LinkSecondary
		e.pendingRecommendation = nil
		quote := "You clicked it yourself! Don't blame me if your hotspot quota disappears!"
		e.currentQuote = quote
		e.addEventLocked("warn", "Action Executed", "Switched active metric to Secondary (Wi-Fi) per user request", quote)
		if e.metricMgr != nil && routing.IsElevated() {
			if err := e.metricMgr.ApplyPair(cfg.PrimaryAdapter, cfg.PrimaryInactiveMetric, cfg.SecondaryAdapter, cfg.SecondaryActiveMetric); err != nil {
				e.addEventLocked("error", "Metric Apply Error", fmt.Sprintf("Failed to apply secondary metric: %v", err), "")
			}
		}

	case "switch_primary":
		e.activeLink = LinkPrimary
		e.pendingRecommendation = nil
		quote := "Hmph, back to cable like you should! Saving your precious mobile data now!"
		e.currentQuote = quote
		e.addEventLocked("success", "Action Executed", "Restored active metric to Primary (Ethernet) per user request", quote)
		if e.metricMgr != nil && routing.IsElevated() {
			if err := e.metricMgr.ApplyPair(cfg.PrimaryAdapter, cfg.PrimaryActiveMetric, cfg.SecondaryAdapter, cfg.SecondaryInactiveMetric); err != nil {
				e.addEventLocked("error", "Metric Restore Error", fmt.Sprintf("Failed to restore primary metric: %v", err), "")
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
		quote := fmt.Sprintf("Hopping over to Wi-Fi SSID '%s' as you commanded!", target)
		e.currentQuote = quote
		e.addEventLocked("warn", "Wi-Fi Roaming Executed", fmt.Sprintf("Connecting to Wi-Fi profile: %s per user action", target), quote)
		if e.wifiMgr != nil {
			go func(t, iface string) {
				_ = e.wifiMgr.Connect(t, "", iface)
			}(target, cfg.SecondaryAdapter)
		}

	case "ignore":
		e.pendingRecommendation = nil
		e.lastToastTime = time.Now()
		quote := "Hmph! Ignoring my advice? Fine, enjoy your packet loss, baka!"
		e.currentQuote = quote
		e.addEventLocked("info", "Recommendation Ignored", "Dismissed failover recommendation", quote)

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
	if e.metricMgr != nil {
		e.metricMgr.BackupOriginalMetrics(cfg.PrimaryAdapter, cfg.SecondaryAdapter)

		// Set initial priority if admin (a restored "force Wi-Fi" mode starts on Wi-Fi)
		if routing.IsElevated() {
			pm, sm := cfg.PrimaryActiveMetric, cfg.SecondaryInactiveMetric
			if e.mode == ModeForceSecondary {
				pm, sm = cfg.PrimaryInactiveMetric, cfg.SecondaryActiveMetric
			}
			if err := e.metricMgr.ApplyPair(
				cfg.PrimaryAdapter, pm,
				cfg.SecondaryAdapter, sm,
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
	e.pendingRecommendation = nil
	e.lastToastTime = time.Time{}
	e.roamingActive = false
	e.fallbackSSID = ""
	e.addEventLocked("info", "Settings Loaded", fmt.Sprintf("Applied settings in %s mode", e.mode), "")

	if e.metricMgr != nil {
		e.metricMgr.Restore()
		e.metricMgr.BackupOriginalMetrics(cfg.PrimaryAdapter, cfg.SecondaryAdapter)
		if routing.IsElevated() {
			pm, sm := cfg.PrimaryActiveMetric, cfg.SecondaryInactiveMetric
			if e.mode == ModeForceSecondary {
				pm, sm = cfg.PrimaryInactiveMetric, cfg.SecondaryActiveMetric
			}
			if err := e.metricMgr.ApplyPair(cfg.PrimaryAdapter, pm, cfg.SecondaryAdapter, sm); err != nil {
				e.addEventLocked("error", "Metric Apply Error", fmt.Sprintf("Failed to apply metrics: %v", err), "")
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
	for _, ssid := range cfg.WifiPrioritySSIDs {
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

func (e *Engine) checkWifiRoamingLocked(cfg *config.Config, sStat *probe.InterfaceStats) bool {
	if !cfg.AutoWifiRoaming || e.wifiMgr == nil {
		return false
	}

	cooldown := time.Duration(cfg.WifiRoamCooldownSec) * time.Second
	if cooldown <= 0 {
		cooldown = 30 * time.Second
	}
	if time.Since(e.lastWifiRoam) < cooldown {
		return false
	}

	currentSSID, _, _ := e.wifiMgr.GetCurrentSSID(cfg.SecondaryAdapter)
	profiles, _ := e.wifiMgr.ListProfiles()

	profileSet := make(map[string]bool)
	for _, p := range profiles {
		profileSet[p] = true
	}

	var targetSSID string
	for _, ssid := range cfg.WifiPrioritySSIDs {
		if ssid != currentSSID && (len(profileSet) == 0 || profileSet[ssid]) {
			targetSSID = ssid
			break
		}
	}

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
				CreatedAt: time.Now(),
			}
			quote := "Current Wi-Fi is unresponsive! Want me to hop over to another hotspot?"
			e.currentQuote = quote
			e.addEventLocked("warn", "Wi-Fi Roaming Recommended", fmt.Sprintf("Wi-Fi unresponsive. Recommended hopping to SSID: %s", targetSSID), quote)

			if e.canSendToastLocked(cfg) {
				lang := i18n.Resolve(cfg.Language)
				e.lastToastTime = time.Now()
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

	e.lastWifiRoam = time.Now()
	e.roamingActive = true
	e.fallbackSSID = targetSSID

	quote := "Ugh! This Wi-Fi is acting up! I'm hopping over to your mobile hotspot, don't complain!"
	e.currentQuote = quote

	msg := fmt.Sprintf("Wi-Fi Roaming: Current Wi-Fi is unresponsive! Hopping to fallback SSID: %s!", targetSSID)
	e.addEventLocked("warn", "Wi-Fi Roaming", msg, quote)

	go func(target, iface string) {
		_ = e.wifiMgr.Connect(target, "", iface)
	}(targetSSID, cfg.SecondaryAdapter)

	return true
}

func (e *Engine) checkWifiFailbackLocked(cfg *config.Config) {
	if !cfg.AutoWifiRoaming || e.wifiMgr == nil || len(cfg.WifiPrioritySSIDs) == 0 {
		return
	}

	preferredSSID := cfg.WifiPrioritySSIDs[0]
	currentSSID, _, _ := e.wifiMgr.GetCurrentSSID(cfg.SecondaryAdapter)

	// If we're on a fallback SSID (e.g. roamingActive is true or currentSSID != preferredSSID)
	if e.roamingActive || (currentSSID != "" && currentSSID != preferredSSID) {
		cooldown := time.Duration(cfg.WifiRoamCooldownSec) * time.Second
		if cooldown <= 0 {
			cooldown = 30 * time.Second
		}
		if time.Since(e.lastWifiRoam) < cooldown {
			return
		}

		profiles, _ := e.wifiMgr.ListProfiles()
		profileSet := make(map[string]bool)
		for _, p := range profiles {
			profileSet[p] = true
		}

		if len(profileSet) > 0 && !profileSet[preferredSSID] {
			return
		}

		e.roamingActive = false
		e.fallbackSSID = ""
		e.lastWifiRoam = time.Now()

		quote := "Ethernet is back online, so I'm reconnecting your Wi-Fi back to preferred SSID! Don't waste mobile data!"
		e.currentQuote = quote
		msg := fmt.Sprintf("Primary connection restored. Reconnecting secondary Wi-Fi from '%s' back to preferred SSID '%s'",
			currentSSID, preferredSSID)
		e.addEventLocked("success", "Wi-Fi Failback", msg, quote)

		go func(target, iface string) {
			_ = e.wifiMgr.Connect(target, "", iface)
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

	// Monitor active Wi-Fi health for smart Wi-Fi to Wi-Fi roaming
	wiFiIsActive := e.activeLink == LinkSecondary || primaryIsDown
	wifiFailThresh := cfg.WifiFailoverThreshold
	if wifiFailThresh <= 0 {
		wifiFailThresh = 3
	}
	wiFiIsUnresponsive := sStat.State == probe.StateDown ||
		sStat.State == probe.StateDisconnected ||
		sStat.PacketLoss >= 80.0 ||
		sStat.ConsecutiveFailures >= wifiFailThresh

	roamed := false
	if wiFiIsActive && wiFiIsUnresponsive {
		roamed = e.checkWifiRoamingLocked(cfg, sStat)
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
						quote := "Ethernet is completely dead! Should I switch to your hotspot, or are you hoarding your quota?"
						e.currentQuote = quote
						e.addEventLocked("warn", "Failover Recommended", fmt.Sprintf("Primary (%s) is down! Recommended: Switch to Secondary (%s)", pStat.ConfiguredName, sStat.ConfiguredName), quote)

						if e.canSendToastLocked(cfg) {
							lang := i18n.Resolve(cfg.Language)
							e.lastToastTime = time.Now()
							_ = e.notifier.Notify(notify.Notification{
								Kind:         notify.KindFailoverAsk,
								Title:        i18n.T(lang, "notify.ask.title", pStat.ConfiguredName),
								Body:         i18n.T(lang, "notify.ask.body", sStat.ConfiguredName),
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

					if e.canSendToastLocked(cfg) {
						lang := i18n.Resolve(cfg.Language)
						e.lastToastTime = time.Now()
						_ = e.notifier.Notify(notify.Notification{
							Kind:  notify.KindFailover,
							Title: i18n.T(lang, "notify.failover.title", sStat.ConfiguredName),
							Body:  i18n.T(lang, "notify.failover.body", pStat.ConfiguredName, sStat.ConfiguredName),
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
				if e.metricMgr != nil && routing.IsElevated() {
					if err := e.metricMgr.ApplyPair(
						cfg.PrimaryAdapter, cfg.PrimaryActiveMetric,
						cfg.SecondaryAdapter, cfg.SecondaryInactiveMetric,
					); err != nil {
						e.addEventLocked("error", "Metric Revert Error", fmt.Sprintf("Failed to revert metrics: %v", err), "")
					}
				}
			}

			if !roamed {
				e.currentQuote = randomQuote(bothDownQuotes)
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
					quote := "Ethernet is back online! Switch back now so you don't burn through mobile data!"
					e.currentQuote = quote
					e.addEventLocked("info", "Recovery Recommended", fmt.Sprintf("Primary (%s) has recovered. Recommended: Switch back to Primary", pStat.ConfiguredName), quote)

					if cfg.NotifyOnRecovery && e.canSendToastLocked(cfg) {
						lang := i18n.Resolve(cfg.Language)
						e.lastToastTime = time.Now()
						_ = e.notifier.Notify(notify.Notification{
							Kind:         notify.KindRecoveredAsk,
							Title:        i18n.T(lang, "notify.recovered.title", pStat.ConfiguredName),
							Body:         i18n.T(lang, "notify.recover.ask.body", pStat.ConfiguredName),
							Action:       notify.ActionSwitchToPrimary,
							ActionLabel:  i18n.T(lang, "notify.recover.switch"),
							DismissLabel: i18n.T(lang, "notify.ask.ignore"),
						})
					}
				}
			} else {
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

				if cfg.NotifyOnRecovery && e.canSendToastLocked(cfg) {
					lang := i18n.Resolve(cfg.Language)
					e.lastToastTime = time.Now()
					_ = e.notifier.Notify(notify.Notification{
						Kind:  notify.KindRecovered,
						Title: i18n.T(lang, "notify.recovered.title", pStat.ConfiguredName),
						Body:  i18n.T(lang, "notify.recovered.body", pStat.ConfiguredName),
					})
				}
			}
		} else {
			if rand.Intn(15) == 0 {
				e.currentQuote = randomQuote(healthyQuotes)
			}
		}

		// Auto-failback check for Wi-Fi roaming
		e.checkWifiFailbackLocked(cfg)
	} else if (pStat.State == probe.StateDown || pStat.State == probe.StateDisconnected) &&
		(sStat.State == probe.StateDown || sStat.State == probe.StateDisconnected) {
		if !roamed {
			e.currentQuote = randomQuote(bothDownQuotes)
		}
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
	quote := e.currentQuote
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
		TsundereQuote:         quote,
		IsAdmin:               routing.IsElevated(),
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
}

// Summary returns a lightweight status snapshot.
func (e *Engine) Summary() Summary {
	e.mu.RLock()
	sum := Summary{
		Mode:       e.mode,
		ActiveLink: e.activeLink,
		Pending:    e.pendingRecommendation != nil,
	}
	if e.activeLink == LinkSecondary {
		sum.ActiveSSID = e.cachedActiveSSID
	}
	e.mu.RUnlock()

	cfg := e.cfg.Clone()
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
	return sum
}
