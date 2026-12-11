package config

import (
	"path/filepath"
	"testing"
)

func TestFirstRunAndEmptyPrimaryRoundTrip(t *testing.T) {
	old := hasEthernet
	t.Cleanup(func() { hasEthernet = old })

	for _, c := range []struct {
		ethernet bool
		want     string
	}{{true, "Ethernet"}, {false, ""}} {
		hasEthernet = func() bool { return c.ethernet }
		path := filepath.Join(t.TempDir(), "config.json")
		for _, step := range []string{"first run", "reload"} {
			cfg, err := Load(path)
			if err != nil {
				t.Fatalf("%s: %v", step, err)
			}
			if cfg.PrimaryAdapter != c.want {
				t.Fatalf("%s, ethernet=%v: primary %q, want %q", step, c.ethernet, cfg.PrimaryAdapter, c.want)
			}
			// A saved config is never changed by detection.
			hasEthernet = func() bool { return !c.ethernet }
		}
	}
}
