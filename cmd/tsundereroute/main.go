// The backend is the "TsundereRoute" Windows service. The same executable runs
// in the foreground from a terminal for development.
//
// Build GUI binary (no console window when launched from Explorer; attaches to
// parent console when invoked from a terminal):
//
//	go build -ldflags "-H=windowsgui" -o TsundereRoute.exe ./cmd/tsundereroute
package main

import (
	"errors"
	"flag"
	"fmt"
	"io"
	"log"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/desktop"
	"github.com/DarkTama/TsundereRoute/internal/server"
	"github.com/DarkTama/TsundereRoute/internal/sysexec"
	"github.com/DarkTama/TsundereRoute/internal/winsvc"
)

var version = "1.0.0"

func main() {
	desktop.AttachParentConsole()

	configPathFlag := flag.String("config", config.DefaultConfigFileName, "Path to configuration file (foreground mode)")
	portFlag := flag.Int("port", 0, "Override HTTP API server port (e.g. 9099)")
	primaryFlag := flag.String("primary", "", "Override primary adapter name (foreground mode)")
	secondaryFlag := flag.String("secondary", "", "Override secondary adapter name (foreground mode)")
	serviceFlag := flag.String("service", "", "Manage the Windows service: install, uninstall, start or stop (needs administrator)")
	autostartFlag := flag.String("autostart", "", "Obsolete: only removes the old logon task (the UI manages autostart)")
	quitFlag := flag.Bool("quit", false, "Ask a running foreground instance to exit cleanly and wait up to 10s")
	showUIFlag := flag.Bool("show-ui", false, "Open the native UI window and exit")
	backgroundFlag := flag.Bool("background", false, "Obsolete: start the native UI in the tray and exit")
	versionFlag := flag.Bool("version", false, "Show version and exit")
	noElevateFlag := flag.Bool("no-elevate", false, "Run in the foreground even without a console (development)")

	flag.Parse()

	opts := options{configPath: *configPathFlag, port: *portFlag, primary: *primaryFlag, secondary: *secondaryFlag}
	flag.Visit(func(f *flag.Flag) {
		if f.Name == "config" {
			opts.configExplicit = true
		}
	})

	isService, err := winsvc.IsService()
	if err != nil {
		log.Fatalf("❌ Cannot determine how the process was started: %v", err)
	}
	if isService {
		runService(opts)
		return
	}

	switch {
	case *versionFlag:
		fmt.Printf("TsundereRoute v%s (Windows Automatic Failover Router)\n", version)
	case *serviceFlag != "":
		if err := manageService(*serviceFlag); err != nil {
			fmt.Fprintf(os.Stderr, "service %s: %v\n", *serviceFlag, err)
			os.Exit(1)
		}
	case *autostartFlag != "":
		if err := desktop.RemoveLegacyAutostartTask(); err != nil {
			fmt.Fprintf(os.Stderr, "remove old logon task: %v\n", err)
			os.Exit(1)
		}
	case *quitFlag:
		if err := quitRunningInstance(desktop.DataDir(), 10*time.Second); err != nil {
			log.Fatalf("❌ Failed to quit TsundereRoute: %v", err)
		}
	case *showUIFlag:
		exitOnError(launchUI("--show"))
	case *backgroundFlag:
		exitOnError(launchUI("--tray"))
	case !*noElevateFlag && !desktop.HasConsole():
		// Double-clicked: the service does the routing, so show the app.
		exitOnError(launchUI("--show"))
	default:
		runForeground(opts)
	}
}

func exitOnError(err error) {
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

func manageService(command string) error {
	switch strings.ToLower(strings.TrimSpace(command)) {
	case "install":
		exe, err := os.Executable()
		if err != nil {
			return err
		}
		if real, err := filepath.EvalSymlinks(exe); err == nil {
			exe = real
		}
		return winsvc.Install(exe)
	case "uninstall":
		return winsvc.Uninstall()
	case "start":
		return winsvc.Start()
	case "stop":
		return winsvc.Stop()
	default:
		return fmt.Errorf("unknown command %q (use install, uninstall, start or stop)", command)
	}
}

func launchUI(arg string) error {
	exe, found := desktop.FindUIExecutable()
	if !found {
		return fmt.Errorf("%s not found", desktop.UIExeName)
	}
	return sysexec.GUICommand(exe, arg).Start()
}

func quitRunningInstance(dataDir string, timeout time.Duration) error {
	rt, err := server.ReadRuntimeFile(dataDir)
	if err != nil {
		if errors.Is(err, os.ErrNotExist) {
			return nil
		}
		return fmt.Errorf("read runtime.json: %w", err)
	}

	baseURL := strings.TrimRight(rt.BaseURL, "/")
	if baseURL == "" {
		baseURL = fmt.Sprintf("http://%s", config.DefaultConfig().ListenAddr)
	}
	targetURL := baseURL + "/api/quit"

	req, err := http.NewRequest(http.MethodPost, targetURL, nil)
	if err != nil {
		return fmt.Errorf("build quit request: %w", err)
	}
	req.Header.Set("Authorization", "Bearer "+rt.Token)

	client := &http.Client{Timeout: 5 * time.Second}
	resp, err := client.Do(req)
	if err != nil {
		if rt.PID > 0 && !desktop.IsProcessAlive(rt.PID) {
			server.RemoveRuntimeFile(dataDir)
			return nil
		}
		return fmt.Errorf("send quit request to %s: %w", targetURL, err)
	}
	respBody, _ := io.ReadAll(resp.Body)
	_ = resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		return fmt.Errorf("daemon returned status %d: %s", resp.StatusCode, strings.TrimSpace(string(respBody)))
	}

	deadline := time.Now().Add(timeout)
	runtimePath := filepath.Join(dataDir, "runtime.json")
	for {
		if _, statErr := os.Stat(runtimePath); errors.Is(statErr, os.ErrNotExist) {
			break
		}
		if time.Now().After(deadline) {
			return fmt.Errorf("timed out after %s waiting for runtime.json removal", timeout)
		}
		time.Sleep(50 * time.Millisecond)
	}

	if rt.PID > 0 {
		remaining := time.Until(deadline)
		if remaining <= 0 {
			remaining = 100 * time.Millisecond
		}
		if err := desktop.WaitProcessExit(rt.PID, remaining); err != nil {
			return err
		}
	}

	return nil
}
