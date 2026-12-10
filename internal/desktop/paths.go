// Package desktop holds the Windows desktop-integration helpers that make
// TsundereRoute behave like a normal tray app: config/log locations,
// self-elevation, single-instance, autostart, and opening the dashboard.
package desktop

import (
	"os"
	"path/filepath"
)

// AppName is used for the scheduled task, mutex and data folder names.
const AppName = "TsundereRoute"

// ResolveConfigPath picks the config file location.
//
//   - An explicit -config flag always wins (relative paths resolve against the
//     working directory).
//   - Otherwise a config in the working directory is used if it already exists
//     (keeps `go run` and console workflows working).
//   - Otherwise the config lives next to the executable, so autostart (which
//     runs with System32 as the working directory) finds the same file.
func ResolveConfigPath(flagValue string, explicit bool) string {
	if explicit {
		if abs, err := filepath.Abs(flagValue); err == nil {
			return abs
		}
		return flagValue
	}
	if cwd, err := os.Getwd(); err == nil {
		p := filepath.Join(cwd, flagValue)
		if _, err := os.Stat(p); err == nil {
			return p
		}
	}
	if exe, err := os.Executable(); err == nil {
		if real, err := filepath.EvalSymlinks(exe); err == nil {
			exe = real
		}
		return filepath.Join(filepath.Dir(exe), flagValue)
	}
	return flagValue
}

// DataDir returns %LOCALAPPDATA%\TsundereRoute (created on demand), falling
// back to the temp directory.
func DataDir() string {
	base, err := os.UserCacheDir() // %LOCALAPPDATA% on Windows
	if err != nil {
		base = os.TempDir()
	}
	dir := filepath.Join(base, AppName)
	_ = os.MkdirAll(dir, 0o755)
	return dir
}

// OpenLogFile opens the app log for appending, truncating it first when it has
// grown past 5 MB so it never grows without bound.
func OpenLogFile() (*os.File, string, error) {
	p := filepath.Join(DataDir(), "tsundereroute.log")
	flags := os.O_CREATE | os.O_WRONLY | os.O_APPEND
	if fi, err := os.Stat(p); err == nil && fi.Size() > 5<<20 {
		flags = os.O_CREATE | os.O_WRONLY | os.O_TRUNC
	}
	f, err := os.OpenFile(p, flags, 0o644)
	return f, p, err
}
