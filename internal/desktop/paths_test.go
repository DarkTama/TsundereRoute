package desktop

import (
	"os"
	"path/filepath"
	"testing"
)

func TestResolveConfigPathOrder(t *testing.T) {
	cwd := filepath.Join("C:", "dev", "repo")
	exeDir := filepath.Join("C:", "Program Files", "TsundereRoute")
	dataDir := filepath.Join("C:", "Users", "User", "AppData", "Local", "TsundereRoute")
	cwdCfg := filepath.Join(cwd, "tsundereroute.json")
	exeCfg := filepath.Join(exeDir, "tsundereroute.json")
	dataCfg := filepath.Join(dataDir, "tsundereroute.json")

	t.Run("explicit flag wins even when cwd and exe configs exist", func(t *testing.T) {
		custom := filepath.Join(t.TempDir(), "custom.json")
		got := resolveConfigPath(
			custom,
			true,
			cwd,
			exeDir,
			dataDir,
			func(p string) bool { return p == cwdCfg || p == exeCfg || p == dataCfg },
		)
		if got != custom {
			t.Fatalf("resolveConfigPath() = %q, want %q", got, custom)
		}
	})

	t.Run("cwd config beats exe dir and data dir", func(t *testing.T) {
		got := resolveConfigPath(
			"tsundereroute.json",
			false,
			cwd,
			exeDir,
			dataDir,
			func(p string) bool { return p == cwdCfg || p == exeCfg || p == dataCfg },
		)
		if got != cwdCfg {
			t.Fatalf("resolveConfigPath() = %q, want %q", got, cwdCfg)
		}
	})

	t.Run("portable exe dir config beats data dir when cwd has no config", func(t *testing.T) {
		got := resolveConfigPath(
			"tsundereroute.json",
			false,
			cwd,
			exeDir,
			dataDir,
			func(p string) bool { return p == exeCfg || p == dataCfg },
		)
		if got != exeCfg {
			t.Fatalf("resolveConfigPath() = %q, want %q", got, exeCfg)
		}
	})

	t.Run("falls back to DataDir when neither cwd nor exe dir has config", func(t *testing.T) {
		got := resolveConfigPath(
			"tsundereroute.json",
			false,
			cwd,
			exeDir,
			dataDir,
			func(p string) bool { return false },
		)
		if got != dataCfg {
			t.Fatalf("resolveConfigPath() = %q, want %q", got, dataCfg)
		}
	})
}

func TestResolveConfigPathLiveCwdAndFallback(t *testing.T) {
	origWd, err := os.Getwd()
	if err != nil {
		t.Fatalf("Getwd: %v", err)
	}

	tmpDir := t.TempDir()
	t.Cleanup(func() { _ = os.Chdir(origWd) })
	if err := os.Chdir(tmpDir); err != nil {
		t.Fatalf("Chdir(%s): %v", tmpDir, err)
	}

	// Empty cwd (and test binary temp dir has no tsundereroute.json) -> DataDir fallback.
	gotFallback := ResolveConfigPath("tsundereroute.json", false)
	wantFallback := filepath.Join(DataDir(), "tsundereroute.json")
	if gotFallback != wantFallback {
		t.Fatalf("ResolveConfigPath() fallback = %q, want %q", gotFallback, wantFallback)
	}

	// Create ./tsundereroute.json in cwd -> cwd wins.
	cwdFile := filepath.Join(tmpDir, "tsundereroute.json")
	if err := os.WriteFile(cwdFile, []byte("{}"), 0o644); err != nil {
		t.Fatalf("WriteFile: %v", err)
	}
	gotCwd := ResolveConfigPath("tsundereroute.json", false)
	// Resolve symlinks if any on temp dir for comparison.
	if evalGot, err := filepath.EvalSymlinks(gotCwd); err == nil {
		if evalWant, err := filepath.EvalSymlinks(cwdFile); err == nil && evalGot != evalWant {
			t.Fatalf("ResolveConfigPath() cwd = %q, want %q", gotCwd, cwdFile)
		}
	}
}
