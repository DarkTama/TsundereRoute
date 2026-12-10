package userconfig

import (
	"errors"
	"os"
	"path/filepath"
	"testing"

	"github.com/DarkTama/TsundereRoute/internal/config"
)

type fakeResolver struct {
	user   string // "" = nobody logged on
	folder map[string]string
	runs   int
}

func (f *fakeResolver) ActiveUser() (*User, error) {
	if f.user == "" {
		return nil, ErrNoUser
	}
	return &User{
		ID:           "sid-" + f.user,
		Name:         f.user,
		LocalAppData: f.folder[f.user],
		Language:     "id",
		Run:          func(fn func() error) error { f.runs++; return fn() },
		Close:        func() {},
	}, nil
}

func setup(t *testing.T) (*fakeResolver, *config.Config, *Manager, *[]bool) {
	t.Helper()
	f := &fakeResolver{folder: map[string]string{"ana": t.TempDir(), "budi": t.TempDir()}}
	cfg := config.DefaultConfig()
	m := NewManager(f, cfg)
	var applied []bool
	m.OnApply(func(userChanged bool) { applied = append(applied, userChanged) })
	return f, cfg, m, &applied
}

func TestConfigPath(t *testing.T) {
	got := ConfigPath(filepath.Join("C:", "Users", "ana", "AppData", "Local"))
	want := filepath.Join("C:", "Users", "ana", "AppData", "Local", "TsundereRoute", "tsundereroute.json")
	if got != want {
		t.Fatalf("ConfigPath = %q, want %q", got, want)
	}
}

func TestReloadCreatesDefaultsForNewUser(t *testing.T) {
	f, _, m, applied := setup(t)
	f.user = "ana"
	var lang string
	m.OnLanguage(func(l string) { lang = l })

	if err := m.Reload(); err != nil {
		t.Fatal(err)
	}
	if _, err := os.Stat(ConfigPath(f.folder["ana"])); err != nil {
		t.Fatalf("expected default settings file: %v", err)
	}
	if m.ActiveUserName() != "ana" || lang != "id" || f.runs == 0 {
		t.Fatalf("name=%q lang=%q runs=%d", m.ActiveUserName(), lang, f.runs)
	}
	if len(*applied) != 1 || !(*applied)[0] {
		t.Fatalf("applied = %v", *applied)
	}
}

func TestSessionChangeSwitchesUserSettings(t *testing.T) {
	f, cfg, m, applied := setup(t)

	f.user = "ana"
	if err := m.Reload(); err != nil {
		t.Fatal(err)
	}
	cfg.SetMode("force_secondary")
	if err := m.Save(); err != nil {
		t.Fatal(err)
	}

	// Same user, same file (e.g. unlock): nothing to re-apply.
	if err := m.Reload(); err != nil {
		t.Fatal(err)
	}
	if len(*applied) != 1 {
		t.Fatalf("unchanged reload must not re-apply: %v", *applied)
	}

	// Nobody logged on: keep the last config.
	f.user = ""
	if err := m.Reload(); err != nil {
		t.Fatal(err)
	}
	if cfg.GetMode() != "force_secondary" || m.ActiveUserName() != "ana" || len(*applied) != 1 {
		t.Fatalf("mode=%s user=%s applied=%v", cfg.GetMode(), m.ActiveUserName(), *applied)
	}
	if err := m.Save(); err != nil {
		t.Fatalf("Save without a user must be a no-op: %v", err)
	}

	// Another user gets their own (default) settings.
	f.user = "budi"
	if err := m.Reload(); err != nil {
		t.Fatal(err)
	}
	if cfg.GetMode() != "auto" || m.ActiveUserName() != "budi" {
		t.Fatalf("mode=%s user=%s", cfg.GetMode(), m.ActiveUserName())
	}

	// And the first user gets theirs back.
	f.user = "ana"
	if err := m.Reload(); err != nil {
		t.Fatal(err)
	}
	if cfg.GetMode() != "force_secondary" {
		t.Fatalf("ana's mode = %s", cfg.GetMode())
	}
	if len(*applied) != 3 {
		t.Fatalf("applied = %v", *applied)
	}
}

func TestSaveRefusesToOverwriteAnotherUser(t *testing.T) {
	f, cfg, m, _ := setup(t)
	f.user = "ana"
	if err := m.Reload(); err != nil {
		t.Fatal(err)
	}
	reloaded := make(chan struct{})
	m.OnApply(func(bool) { close(reloaded) })

	f.user = "budi" // switched before the session event arrived
	cfg.SetMode("force_primary")
	if err := m.Save(); !errors.Is(err, ErrUserChanged) {
		t.Fatalf("Save = %v, want ErrUserChanged", err)
	}
	<-reloaded // the background reload picks up budi's own defaults
	if cfg.GetMode() != "auto" {
		t.Fatalf("budi got ana's mode: %s", cfg.GetMode())
	}
}

func TestReloadKeepsBrokenFileAside(t *testing.T) {
	f, cfg, m, _ := setup(t)
	f.user = "ana"
	path := ConfigPath(f.folder["ana"])
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, []byte("{broken"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := m.Reload(); err != nil {
		t.Fatal(err)
	}
	if kept, err := os.ReadFile(path + ".invalid"); err != nil || string(kept) != "{broken" {
		t.Fatalf("broken file not kept: %q %v", kept, err)
	}
	if cfg.GetMode() != "auto" {
		t.Fatalf("mode = %s", cfg.GetMode())
	}
}
