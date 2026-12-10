// Package tray runs the notification-area icon and its menu.
package tray

import (
	"fmt"
	"log"
	"time"

	"fyne.io/systray"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/desktop"
	"github.com/DarkTama/TsundereRoute/internal/engine"
	"github.com/DarkTama/TsundereRoute/internal/i18n"
	"github.com/DarkTama/TsundereRoute/internal/probe"
)

// Deps is everything the tray needs from the rest of the app.
type Deps struct {
	Engine       *engine.Engine
	Config       *config.Config
	SaveConfig   func() error
	DashboardURL string
	IsAdmin      bool
	// OnQuit runs on the tray goroutine after the user picks Quit; it should
	// restore metrics and stop servers. The process exits when Run returns.
	OnQuit func()
}

type menu struct {
	status    *systray.MenuItem
	open      *systray.MenuItem
	auto      *systray.MenuItem
	primary   *systray.MenuItem
	secondary *systray.MenuItem
	ask       *systray.MenuItem
	autostart *systray.MenuItem
	quit      *systray.MenuItem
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

	m := &menu{
		status: systray.AddMenuItem("", ""),
	}
	m.status.Disable()
	systray.AddSeparator()
	m.open = systray.AddMenuItem("", "")
	systray.AddSeparator()
	m.auto = systray.AddMenuItemCheckbox("", "", false)
	m.primary = systray.AddMenuItemCheckbox("", "", false)
	m.secondary = systray.AddMenuItemCheckbox("", "", false)
	systray.AddSeparator()
	m.ask = systray.AddMenuItemCheckbox("", "", false)
	m.autostart = systray.AddMenuItemCheckbox("", "", desktop.AutostartEnabled())
	if !d.IsAdmin {
		m.autostart.Disable()
	}
	systray.AddSeparator()
	m.quit = systray.AddMenuItem("", "")

	openDashboard := func() {
		if err := desktop.OpenURL(d.DashboardURL); err != nil {
			log.Printf("tray: open dashboard: %v", err)
		}
	}
	systray.SetOnTapped(openDashboard)

	refresh := func() { m.render(d) }
	refresh()

	sub := d.Engine.Subscribe()
	go func() {
		// Engine notifications fire on every probe cycle; a ticker also picks
		// up config changes (language, adapter names) made from the dashboard.
		tick := time.NewTicker(3 * time.Second)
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
				openDashboard()
			case <-m.auto.ClickedCh:
				d.setMode(engine.ModeAuto)
			case <-m.primary.ClickedCh:
				d.setMode(engine.ModeForcePrimary)
			case <-m.secondary.ClickedCh:
				d.setMode(engine.ModeForceSecondary)
			case <-m.ask.ClickedCh:
				d.toggleAskFirst()
			case <-m.autostart.ClickedCh:
				want := !m.autostart.Checked()
				if err := desktop.SetAutostart(want); err != nil {
					log.Printf("tray: autostart: %v", err)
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

func (d Deps) toggleAskFirst() {
	cfg := d.Config.Clone()
	if cfg.FailoverPolicy == "ask_first" {
		cfg.FailoverPolicy = "auto"
	} else {
		cfg.FailoverPolicy = "ask_first"
	}
	if err := d.Config.UpdateFrom(cfg); err != nil {
		log.Printf("tray: policy: %v", err)
		return
	}
	if d.SaveConfig != nil {
		if err := d.SaveConfig(); err != nil {
			log.Printf("tray: save config: %v", err)
		}
	}
}

func (m *menu) render(d Deps) {
	sum := d.Engine.Summary()
	lang := i18n.Resolve(d.Config.Clone().Language)

	var status string
	var state iconState
	switch {
	case sum.PrimaryState == "" && sum.SecondaryState == "":
		status, state = i18n.T(lang, "tray.status.starting"), iconIdle
	case isDown(sum.PrimaryState) && isDown(sum.SecondaryState):
		status, state = i18n.T(lang, "tray.status.none"), iconDown
	case sum.ActiveLink == engine.LinkSecondary:
		status, state = i18n.T(lang, "tray.status.secondary", sum.SecondaryName), iconFailover
	case isDown(sum.PrimaryState):
		// Primary is dead but we haven't switched (ask-first pending, forced mode, or no admin).
		status, state = i18n.T(lang, "tray.status.none"), iconDown
	default:
		status, state = i18n.T(lang, "tray.status.primary", sum.PrimaryName), iconOK
	}
	if sum.LatencyMs > 0 && state != iconDown {
		status = fmt.Sprintf("%s · %.0f ms", status, sum.LatencyMs)
	}
	if !d.IsAdmin {
		status = i18n.T(lang, "tray.status.readonly")
		if state != iconDown {
			state = iconIdle
		}
	}

	systray.SetIcon(iconBytes(state))
	systray.SetTooltip(i18n.T(lang, "tray.tooltip", status))
	m.status.SetTitle(status)
	m.open.SetTitle(i18n.T(lang, "tray.open"))
	m.auto.SetTitle(i18n.T(lang, "tray.mode.auto"))
	m.primary.SetTitle(i18n.T(lang, "tray.mode.primary", sum.PrimaryName))
	m.secondary.SetTitle(i18n.T(lang, "tray.mode.secondary", sum.SecondaryName))
	m.ask.SetTitle(i18n.T(lang, "tray.ask"))
	m.autostart.SetTitle(i18n.T(lang, "tray.autostart"))
	m.quit.SetTitle(i18n.T(lang, "tray.quit"))

	setChecked(m.auto, sum.Mode == engine.ModeAuto)
	setChecked(m.primary, sum.Mode == engine.ModeForcePrimary)
	setChecked(m.secondary, sum.Mode == engine.ModeForceSecondary)
	setChecked(m.ask, sum.FailoverPolicy == "ask_first")
	setChecked(m.autostart, desktop.AutostartEnabled())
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
