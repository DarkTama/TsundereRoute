// Package userconfig keeps the shared in-memory config in step with the
// settings file of the user at the console. The backend runs as LocalSystem,
// so every access to that file happens with the user's own rights.
package userconfig

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"log"
	"os"
	"path/filepath"
	"sync"

	"github.com/DarkTama/TsundereRoute/internal/config"
)

// ErrNoUser means nobody is logged on at the console.
var ErrNoUser = errors.New("no user logged on at the console")

// ErrUserChanged is returned by Save when another user took over the console;
// their settings are loaded instead of being overwritten.
var ErrUserChanged = errors.New("the active user changed; settings were not saved")

// User is the user at the console.
type User struct {
	// ID identifies the user (SID). It is never exposed by the API.
	ID string
	// Name is the account name shown in the UI.
	Name string
	// LocalAppData is the user's %LOCALAPPDATA%.
	LocalAppData string
	// Language is the user's Windows display language ("en", "id" or "").
	Language string
	// Run executes fn with the user's rights.
	Run func(fn func() error) error
	// Close releases the user's token.
	Close func()
}

// Resolver finds the user at the console.
type Resolver interface {
	ActiveUser() (*User, error)
}

// ConfigPath returns the settings file inside a user's %LOCALAPPDATA%.
func ConfigPath(localAppData string) string {
	return filepath.Join(localAppData, "TsundereRoute", config.DefaultConfigFileName)
}

// Manager loads and saves the active user's settings into one shared Config.
type Manager struct {
	resolver Resolver
	cfg      *config.Config

	reloadMu sync.Mutex // serialises Reload, including its callbacks

	mu       sync.Mutex // guards the fields below and file access
	userID   string
	userName string
	onLang   func(lang string)
	onApply  func(userChanged bool)
}

// NewManager creates a Manager that updates cfg in place.
func NewManager(resolver Resolver, cfg *config.Config) *Manager {
	return &Manager{resolver: resolver, cfg: cfg}
}

// OnLanguage is called with the user's display language after each reload.
func (m *Manager) OnLanguage(fn func(lang string)) {
	m.mu.Lock()
	defer m.mu.Unlock()
	m.onLang = fn
}

// OnApply is called after a reload changed the config.
func (m *Manager) OnApply(fn func(userChanged bool)) {
	m.mu.Lock()
	defer m.mu.Unlock()
	m.onApply = fn
}

// ActiveUserName is the name of the user whose settings are in use ("" before
// anyone logged on).
func (m *Manager) ActiveUserName() string {
	m.mu.Lock()
	defer m.mu.Unlock()
	return m.userName
}

// Reload reads the console user's settings, creating them with defaults if
// missing. With nobody logged on the current config stays in effect.
func (m *Manager) Reload() error {
	m.reloadMu.Lock()
	defer m.reloadMu.Unlock()

	u, err := m.resolver.ActiveUser()
	if errors.Is(err, ErrNoUser) {
		return nil
	}
	if err != nil {
		return err
	}
	defer u.Close()

	m.mu.Lock()
	var loaded *config.Config
	err = u.Run(func() error {
		var loadErr error
		loaded, loadErr = loadOrReset(ConfigPath(u.LocalAppData))
		return loadErr
	})
	if err != nil {
		m.mu.Unlock()
		return fmt.Errorf("load settings of %s: %w", u.Name, err)
	}
	userChanged := u.ID != m.userID
	changed := userChanged || !same(m.cfg, loaded)
	if changed {
		m.cfg.ReplaceFrom(loaded)
	}
	m.userID, m.userName = u.ID, u.Name
	onLang, onApply := m.onLang, m.onApply
	m.mu.Unlock()

	if onLang != nil {
		onLang(u.Language)
	}
	if changed && onApply != nil {
		onApply(userChanged)
	}
	return nil
}

// Save writes the config to the console user's file. With nobody logged on it
// does nothing: the change stays in memory only.
func (m *Manager) Save() error {
	u, err := m.resolver.ActiveUser()
	if errors.Is(err, ErrNoUser) {
		return nil
	}
	if err != nil {
		return err
	}
	defer u.Close()

	m.mu.Lock()
	defer m.mu.Unlock()
	if u.ID != m.userID {
		go func() {
			if err := m.Reload(); err != nil {
				log.Printf("⚠️  Reload after user change failed: %v", err)
			}
		}()
		return ErrUserChanged
	}
	return u.Run(func() error {
		return config.Save(ConfigPath(u.LocalAppData), m.cfg)
	})
}

// loadOrReset loads path; an unreadable file is kept as *.invalid and replaced
// by defaults so one broken file cannot stop the service.
func loadOrReset(path string) (*config.Config, error) {
	cfg, err := config.Load(path)
	if err == nil {
		return cfg, nil
	}
	if renameErr := os.Rename(path, path+".invalid"); renameErr != nil {
		return nil, err
	}
	log.Printf("⚠️  %v; kept as %s.invalid and using defaults", err, path)
	return config.Load(path)
}

func same(a, b *config.Config) bool {
	x, errX := json.Marshal(a.Clone())
	y, errY := json.Marshal(b.Clone())
	return errX == nil && errY == nil && bytes.Equal(x, y)
}
