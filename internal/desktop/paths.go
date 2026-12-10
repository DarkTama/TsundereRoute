// Package desktop holds the Windows desktop-integration helpers that make
// TsundereRoute behave like a normal tray app: config/log locations,
// self-elevation, single-instance, autostart, and opening the native UI.
package desktop

import (
	"os"
	"path/filepath"
	"strings"
)

// AppName is used for the scheduled task, mutex and data folder names.
const AppName = "TsundereRoute"

// UIExeName is the filename of the native WinUI 3 companion executable.
const UIExeName = "TsundereRoute.UI.exe"

// ResolveConfigPath picks the config file location in priority order:
//
//  1. An explicit -config flag (relative paths resolve against the working directory).
//  2. ./tsundereroute.json in the working directory, if the file exists (dev).
//  3. <exe dir>\tsundereroute.json, if the file exists (portable).
//  4. %LOCALAPPDATA%\TsundereRoute\tsundereroute.json (desktop.DataDir()).
func ResolveConfigPath(flagValue string, explicit bool) string {
	cwd, _ := os.Getwd()
	exeDir := ""
	if exe, err := os.Executable(); err == nil {
		if real, err := filepath.EvalSymlinks(exe); err == nil {
			exe = real
		}
		exeDir = filepath.Dir(exe)
	}
	return resolveConfigPath(
		flagValue,
		explicit,
		cwd,
		exeDir,
		DataDir(),
		func(p string) bool {
			fi, err := os.Stat(p)
			return err == nil && !fi.IsDir()
		},
	)
}

func resolveConfigPath(flagValue string, explicit bool, cwd, exeDir, dataDir string, exists func(string) bool) string {
	if flagValue == "" {
		flagValue = "tsundereroute.json"
	}
	if explicit {
		if abs, err := filepath.Abs(flagValue); err == nil {
			return abs
		}
		return flagValue
	}
	if cwd != "" && exists != nil {
		p := filepath.Join(cwd, flagValue)
		if exists(p) {
			return p
		}
	}
	if exeDir != "" && exists != nil {
		p := filepath.Join(exeDir, flagValue)
		if exists(p) {
			return p
		}
	}
	if dataDir != "" {
		return filepath.Join(dataDir, flagValue)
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

// FindUIExecutable locates TsundereRoute.UI.exe using the standard resolution order.
func FindUIExecutable() (string, bool) {
	exeDir := ""
	if exe, err := os.Executable(); err == nil {
		if real, err := filepath.EvalSymlinks(exe); err == nil {
			exe = real
		}
		exeDir = filepath.Dir(exe)
	}
	return ResolveUIExePath(exeDir, os.Getenv, func(p string) bool {
		fi, err := os.Stat(p)
		return err == nil && !fi.IsDir()
	})
}

// ResolveUIExePath resolves the native UI executable path in priority order:
//  1. TSUNDEREROUTE_UI_PATH environment variable
//  2. <exeDir>\ui\TsundereRoute.UI.exe (installer layout)
//  3. <exeDir>\TsundereRoute.UI.exe
func ResolveUIExePath(exeDir string, getenv func(string) string, exists func(string) bool) (string, bool) {
	if getenv != nil {
		env := strings.Trim(strings.TrimSpace(getenv("TSUNDEREROUTE_UI_PATH")), `"`)
		if env != "" && exists(env) {
			return env, true
		}
	}
	if exeDir != "" {
		candidates := []string{
			filepath.Join(exeDir, "ui", UIExeName),
			filepath.Join(exeDir, UIExeName),
		}
		for _, c := range candidates {
			if exists(c) {
				return c, true
			}
		}
	}
	return "", false
}
