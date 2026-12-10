// Package tray runs the notification-area icon and its menu.
package tray

import (
	"fmt"
	"log"
	"strings"
	"time"
	"unicode/utf8"

	"fyne.io/systray"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/desktop"
	"github.com/DarkTama/TsundereRoute/internal/engine"
	"github.com/DarkTama/TsundereRoute/internal/i18n"
	"github.com/DarkTama/TsundereRoute/internal/probe"
)

// Deps is everything the tray needs from the rest of the app.
type Deps struct {
	Engine   *engine.Engine
	Config   *config.Config
	LaunchUI func(args ...string) error
	IsAdmin  bool
	// OnQuit runs on the tray goroutine after the user picks Quit; it should
	// restore metrics and stop servers. The process exits when Run returns.
	OnQuit func()
}

type menu struct {
	status    *systray.MenuItem
	open      *systray.MenuItem
	widget    *systray.MenuItem
	modeMenu  *systray.MenuItem
	auto      *systray.MenuItem
	primary   *systray.MenuItem
	secondary *systray.MenuItem
	autostart *systray.MenuItem
	quit      *systray.MenuItem
}

type presentation struct {
	state   iconState
	status  string
	tooltip string
}

// Run blocks on the Windows message loop until the user quits.
func Run(d Deps) {
	systray.Run(func() { onReady(d) }, func() {
		if d.OnQuit != nil {
			d.OnQuit()
		}
	})
}

// Quit asks the tray loop to stop (e.g. on a console Ctrl+C).
func Quit() { systray.Quit() }

func onReady(d Deps) {
	systray.SetIcon(iconBytes(iconIdle))
	systray.SetTooltip("TsundereRoute")

	autostartOn := desktop.AutostartEnabled()

	m := &menu{
		status: systray.AddMenuItem("", ""),
	}
	m.status.Disable()
	systray.AddSeparator()
	m.open = systray.AddMenuItem("", "")
	m.widget = systray.AddMenuItem("", "")
	systray.AddSeparator()
	m.modeMenu = systray.AddMenuItem("", "")
	m.auto = m.modeMenu.AddSubMenuItemCheckbox("", "", false)
	m.primary = m.modeMenu.AddSubMenuItemCheckbox("", "", false)
	m.secondary = m.modeMenu.AddSubMenuItemCheckbox("", "", false)
	systray.AddSeparator()
	m.autostart = systray.AddMenuItemCheckbox("", "", autostartOn)
	if !d.IsAdmin {
		m.autostart.Disable()
	}
	systray.AddSeparator()
	m.quit = systray.AddMenuItem("", "")

	launchUI := func(args ...string) {
		if d.LaunchUI == nil {
			return
		}
		if err := d.LaunchUI(args...); err != nil {
			log.Printf("tray: launch UI %v: %v", args, err)
		}
	}
	systray.SetOnTapped(func() { launchUI("--show") })

	refresh := func() { m.render(d, autostartOn) }
	refresh()

	sub := d.Engine.Subscribe()
	go func() {
		// Engine notifications fire on state changes; a 1s ticker picks up
		// latency updates and config changes (language, adapter names).
		tick := time.NewTicker(1 * time.Second)
		defer tick.Stop()
		last := time.Time{}
		for {
			select {
			case _, ok := <-sub:
				if !ok {
					return
				}
				if time.Since(last) < 500*time.Millisecond {
					continue
				}
			case <-tick.C:
			case <-m.open.ClickedCh:
				launchUI("--show")
			case <-m.widget.ClickedCh:
				launchUI("--widget")
			case <-m.auto.ClickedCh:
				d.setMode(engine.ModeAuto)
			case <-m.primary.ClickedCh:
				d.setMode(engine.ModeForcePrimary)
			case <-m.secondary.ClickedCh:
				d.setMode(engine.ModeForceSecondary)
			case <-m.autostart.ClickedCh:
				want := !autostartOn
				if err := desktop.SetAutostart(want); err != nil {
					log.Printf("tray: autostart: %v", err)
				} else {
					autostartOn = want
				}
			case <-m.quit.ClickedCh:
				d.Engine.Unsubscribe(sub)
				systray.Quit()
				return
			}
			last = time.Now()
			refresh()
		}
	}()
}

func (d Deps) setMode(mode engine.Mode) {
	if err := d.Engine.SetMode(mode); err != nil {
		log.Printf("tray: set mode: %v", err)
	}
}

func (m *menu) render(d Deps, autostartOn bool) {
	sum := d.Engine.Summary()
	cfgLang := ""
	if d.Config != nil {
		cfgLang = d.Config.Clone().Language
	}
	lang := i18n.Resolve(cfgLang)

	p := buildPresentation(sum, d.IsAdmin, lang)

	systray.SetIcon(iconBytes(p.state))
	systray.SetTooltip(p.tooltip)
	m.status.SetTitle(p.status)
	m.open.SetTitle(i18n.T(lang, "tray.open"))
	m.widget.SetTitle(i18n.T(lang, "tray.widget"))
	m.modeMenu.SetTitle(i18n.T(lang, "tray.mode"))
	m.auto.SetTitle(i18n.T(lang, "tray.mode.auto"))
	m.primary.SetTitle(i18n.T(lang, "tray.mode.primary", sum.PrimaryName))
	m.secondary.SetTitle(i18n.T(lang, "tray.mode.secondary", sum.SecondaryName))
	m.autostart.SetTitle(i18n.T(lang, "tray.autostart"))
	m.quit.SetTitle(i18n.T(lang, "tray.quit"))

	setChecked(m.auto, sum.Mode == engine.ModeAuto)
	setChecked(m.primary, sum.Mode == engine.ModeForcePrimary)
	setChecked(m.secondary, sum.Mode == engine.ModeForceSecondary)
	setChecked(m.autostart, autostartOn)
}

func buildPresentation(sum engine.Summary, isAdmin bool, lang string) presentation {
	var status string
	var state iconState

	primaryUnknown := isUnknown(sum.PrimaryState)
	secondaryUnknown := isUnknown(sum.SecondaryState)

	switch {
	case primaryUnknown && secondaryUnknown:
		status, state = i18n.T(lang, "tray.status.starting"), iconIdle
	case isDown(sum.PrimaryState) && isDown(sum.SecondaryState):
		status, state = i18n.T(lang, "tray.status.none"), iconDown
	case sum.ActiveLink == engine.LinkNone:
		status, state = i18n.T(lang, "tray.status.none"), iconDown
	case sum.ActiveLink == engine.LinkSecondary:
		if isDown(sum.SecondaryState) {
			status, state = i18n.T(lang, "tray.status.none"), iconDown
		} else {
			status, state = i18n.T(lang, "tray.status.secondary", sum.SecondaryName), iconFailover
		}
	default:
		switch sum.PrimaryState {
		case probe.StateHealthy:
			status, state = i18n.T(lang, "tray.status.primary", sum.PrimaryName), iconOK
		case probe.StateDegraded:
			status, state = i18n.T(lang, "tray.status.degraded", sum.PrimaryName), iconFailover
		case probe.StateDown, probe.StateDisconnected:
			status, state = i18n.T(lang, "tray.status.none"), iconDown
		default:
			status, state = i18n.T(lang, "tray.status.starting"), iconIdle
		}
	}

	if sum.LatencyMs > 0 && state != iconDown && state != iconIdle {
		status = fmt.Sprintf("%s · %.0f ms", status, sum.LatencyMs)
	}
	if !isAdmin {
		status = i18n.T(lang, "tray.status.readonly")
	}

	tooltip := buildTooltip(sum, state, lang)
	return presentation{
		state:   state,
		status:  status,
		tooltip: tooltip,
	}
}

func buildTooltip(sum engine.Summary, state iconState, lang string) string {
	var detail string
	switch state {
	case iconDown:
		detail = i18n.T(lang, "tray.status.none")
	case iconIdle:
		detail = i18n.T(lang, "tray.status.starting")
	default:
		var linkName string
		if sum.ActiveLink == engine.LinkSecondary {
			linkName = sum.SecondaryName
		} else {
			linkName = sum.PrimaryName
		}
		if linkName == "" {
			linkName = string(sum.ActiveLink)
		}
		if ssid := strings.TrimSpace(sum.ActiveSSID); ssid != "" {
			detail = fmt.Sprintf("%s (%s)", linkName, ssid)
		} else {
			detail = linkName
		}
		if sum.LatencyMs > 0 {
			detail = fmt.Sprintf("%s · %.0f ms", detail, sum.LatencyMs)
		}
	}
	return truncateRunes(i18n.T(lang, "tray.tooltip", detail), 127)
}

func truncateRunes(s string, max int) string {
	if utf8.RuneCountInString(s) <= max {
		return s
	}
	runes := []rune(s)
	return string(runes[:max-1]) + "…"
}

func isUnknown(s probe.ProbeState) bool {
	return s == "" || s == probe.StateUnknown
}

func isDown(s probe.ProbeState) bool {
	return s == probe.StateDown || s == probe.StateDisconnected
}

func setChecked(item *systray.MenuItem, on bool) {
	if on && !item.Checked() {
		item.Check()
	} else if !on && item.Checked() {
		item.Uncheck()
	}
}
