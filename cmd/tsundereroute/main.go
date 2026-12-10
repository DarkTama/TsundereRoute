// Build GUI binary (no console window when launched from Explorer; attaches to
// parent console when invoked from a terminal):
//
//	go build -ldflags "-H=windowsgui" -o TsundereRoute.exe ./cmd/tsundereroute
package main

import (
	"bytes"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/desktop"
	"github.com/DarkTama/TsundereRoute/internal/engine"
	"github.com/DarkTama/TsundereRoute/internal/i18n"
	"github.com/DarkTama/TsundereRoute/internal/notify"
	"github.com/DarkTama/TsundereRoute/internal/pingmon"
	"github.com/DarkTama/TsundereRoute/internal/probe"
	"github.com/DarkTama/TsundereRoute/internal/routing"
	"github.com/DarkTama/TsundereRoute/internal/server"
	"github.com/DarkTama/TsundereRoute/internal/tray"
	"github.com/DarkTama/TsundereRoute/internal/wifi"
)

var version = "1.0.0"

func main() {
	desktop.AttachParentConsole()

	configPathFlag := flag.String("config", config.DefaultConfigFileName, "Path to configuration file")
	portFlag := flag.Int("port", 0, "Override HTTP API server port (e.g. 9099)")
	primaryFlag := flag.String("primary", "", "Override primary adapter name (e.g. 'Ethernet')")
	secondaryFlag := flag.String("secondary", "", "Override secondary adapter name (e.g. 'Wi-Fi')")
	actionFlag := flag.String("action", "", "Execute action command and forward to running daemon (e.g. 'switch_secondary', 'tsundereroute://action?cmd=switch_secondary')")
	autostartFlag := flag.String("autostart", "", "Configure logon autostart task ('on' or 'off') and exit")
	quitFlag := flag.Bool("quit", false, "Ask the running TsundereRoute instance to exit cleanly and wait up to 10s")
	showUIFlag := flag.Bool("show-ui", false, "Open the native UI window on startup")
	versionFlag := flag.Bool("version", false, "Show version and exit")
	noElevateFlag := flag.Bool("no-elevate", false, "Skip UAC elevation (for development and testing)")
	_ = flag.Bool("background", false, "Start in background tray mode")

	flag.Parse()

	configExplicit := false
	flag.Visit(func(f *flag.Flag) {
		if f.Name == "config" {
			configExplicit = true
		}
	})

	if *versionFlag {
		fmt.Printf("TsundereRoute v%s (Windows Automatic Failover Router)\n", version)
		os.Exit(0)
	}

	if *actionFlag != "" {
		forwardAction(*actionFlag)
		os.Exit(0)
	}

	if *autostartFlag != "" {
		if err := configureAutostart(*autostartFlag); err != nil {
			log.Fatalf("❌ Failed to configure autostart: %v", err)
		}
		os.Exit(0)
	}

	if *quitFlag {
		if err := quitRunningInstance(desktop.DataDir(), 10*time.Second); err != nil {
			log.Fatalf("❌ Failed to quit TsundereRoute: %v", err)
		}
		os.Exit(0)
	}

	i18n.SetSystemDefault(desktop.SystemLanguage())

	// 1. Ensure Administrator privileges (unless -no-elevate is set).
	isAdmin := routing.IsElevated()
	if !isAdmin && !*noElevateFlag {
		err := desktop.RelaunchElevated(os.Args[1:])
		if errors.Is(err, desktop.ErrElevationCancelled) {
			lang := i18n.Resolve("")
			desktop.MessageBox(
				i18n.T(lang, "elevation.cancelled.title"),
				i18n.T(lang, "elevation.cancelled.body"),
			)
			os.Exit(1)
		}
		if err != nil {
			desktop.MessageBox("TsundereRoute", fmt.Sprintf("Failed to elevate: %v", err))
			os.Exit(1)
		}
		os.Exit(0)
	}

	// 2. Single instance: if already running, surface the UI and exit.
	inst, ok := desktop.AcquireSingleInstance()
	if !ok {
		if uiExe, found := desktop.FindUIExecutable(); found {
			if err := desktop.LaunchUnelevated(uiExe, []string{"--show"}); err != nil {
				log.Printf("⚠️  Failed to launch UI: %v", err)
			}
		} else {
			lang := i18n.Resolve("")
			desktop.MessageBox(
				i18n.T(lang, "ui.missing.title"),
				i18n.T(lang, "ui.missing.body"),
			)
		}
		os.Exit(0)
	}
	defer inst.Release()

	// 3. Hide own console window when started from Explorer (for non-windowsgui builds).
	desktop.HideOwnConsole()

	// 4. Write logs to file (and stdout when attached to a console).
	if logFile, logPath, err := desktop.OpenLogFile(); err == nil {
		defer logFile.Close()
		if desktop.HasConsole() {
			log.SetOutput(io.MultiWriter(os.Stdout, logFile))
		} else {
			log.SetOutput(logFile)
		}
		log.Printf("TsundereRoute v%s starting (log: %s, admin: %v)", version, logPath, isAdmin)
	} else {
		log.Printf("⚠️  Could not open log file: %v", err)
	}

	// Load configuration
	cfgPath := desktop.ResolveConfigPath(*configPathFlag, configExplicit)
	cfg, err := config.Load(cfgPath)
	if err != nil {
		log.Fatalf("❌ Error loading config from %s: %v", cfgPath, err)
	}

	if *portFlag > 0 {
		host, _, err := net.SplitHostPort(cfg.ListenAddr)
		if err != nil {
			host = "127.0.0.1"
		}
		cfg.ListenAddr = net.JoinHostPort(host, strconv.Itoa(*portFlag))
	}
	if *primaryFlag != "" {
		cfg.PrimaryAdapter = *primaryFlag
	}
	if *secondaryFlag != "" {
		cfg.SecondaryAdapter = *secondaryFlag
	}

	if !isAdmin {
		log.Println("⚠️  Running without Administrator privileges (monitoring only; route metric switching disabled).")
	}

	if !*noElevateFlag && !notify.IsProtocolRegistered() {
		if exePath, err := os.Executable(); err == nil {
			if err := notify.RegisterProtocol(exePath); err != nil {
				log.Printf("⚠️  Could not register 'tsundereroute://' protocol: %v", err)
			}
		}
	}

	tokenBytes := make([]byte, 32)
	if _, err := rand.Read(tokenBytes); err != nil {
		log.Fatalf("❌ Failed to generate auth token: %v", err)
	}
	token := hex.EncodeToString(tokenBytes)

	notifier := notify.NewNotifier()
	metricMgr := routing.NewMetricManager(cfg.PrimaryAdapter, cfg.SecondaryAdapter)
	wifiMgr := wifi.NewWifiManager()
	prober := probe.NewProber(cfg, metricMgr)
	eng := engine.NewEngine(cfg, metricMgr, wifiMgr, prober, notifier)
	eng.SetOnModeChange(func(_ engine.Mode) {
		if err := config.Save(cfgPath, cfg); err != nil {
			log.Printf("⚠️  Failed to save config to %s: %v", cfgPath, err)
		}
	})

	pmonDeps := pingmon.SystemDeps(func() string { return cfg.PrimaryAdapter })
	pmon := pingmon.New(pmonDeps)
	pmon.Apply(cfg.PingMon)
	if cfg.PingMon.Autostart {
		pmon.Start()
	}

	var shutdown func()
	srv := server.NewServer(
		cfg,
		cfgPath,
		eng,
		wifiMgr,
		pmon,
		server.WithToken(token),
		server.WithVersion(version),
		server.WithOnQuit(func() {
			if shutdown != nil {
				shutdown()
			}
			tray.Quit()
		}),
	)

	dataDir := desktop.DataDir()
	if err := server.WriteRuntimeFile(dataDir, server.RuntimeInfo{
		BaseURL: fmt.Sprintf("http://%s", cfg.ListenAddr),
		Token:   token,
		PID:     os.Getpid(),
		Version: version,
	}); err != nil {
		log.Fatalf("❌ Failed to write runtime.json to %s: %v", dataDir, err)
	}
	defer server.RemoveRuntimeFile(dataDir)

	eng.Start()

	var stopOnce sync.Once
	shutdown = func() {
		stopOnce.Do(func() {
			log.Println("[TsundereRoute] Shutting down and restoring route metrics...")
			server.RemoveRuntimeFile(dataDir)
			eng.Stop()
			pmon.Close()
			_ = srv.Close()
		})
	}

	// Restore metrics on console close / logoff / system shutdown.
	routing.RegisterShutdownHook(shutdown)

	// Handle graceful console/signal shutdown.
	sigCh := make(chan os.Signal, 1)
	signal.Notify(sigCh, os.Interrupt, syscall.SIGTERM)
	go func() {
		sig := <-sigCh
		log.Printf("[TsundereRoute] Received signal %v", sig)
		shutdown()
		tray.Quit()
	}()

	log.Printf("[TsundereRoute] Primary: %s | Secondary: %s | Interval: %dms | Targets: %v",
		cfg.PrimaryAdapter, cfg.SecondaryAdapter, cfg.ProbeIntervalMs, cfg.ProbeTargets)
	log.Printf("[TsundereRoute] Local API listening on http://%s", cfg.ListenAddr)

	go func() {
		if err := srv.Start(); err != nil && !errors.Is(err, http.ErrServerClosed) && !errors.Is(err, syscall.EINTR) {
			log.Printf("❌ API server exited: %v", err)
			tray.Quit()
		}
	}()

	launchUI := func(args ...string) error {
		uiExe, found := desktop.FindUIExecutable()
		if !found {
			lang := i18n.Resolve(cfg.Clone().Language)
			_ = notifier.Notify(notify.Notification{
				Title:   i18n.T(lang, "ui.missing.title"),
				Message: i18n.T(lang, "ui.missing.body"),
			})
			return fmt.Errorf("%s not found", desktop.UIExeName)
		}
		return desktop.LaunchUnelevated(uiExe, args)
	}

	if *showUIFlag {
		go func() {
			if err := launchUI("--show"); err != nil {
				log.Printf("⚠️  Failed to launch UI on startup: %v", err)
			}
		}()
	}

	tray.Run(tray.Deps{
		Engine:   eng,
		Config:   cfg,
		LaunchUI: launchUI,
		IsAdmin:  isAdmin,
		OnQuit:   shutdown,
	})
}

func forwardAction(rawAction string) {
	cmd, ssid, err := notify.ParseAction(rawAction)
	if err != nil {
		log.Fatalf("❌ Invalid action argument %q: %v", rawAction, err)
	}

	rt, err := server.ReadRuntimeFile(desktop.DataDir())
	if err != nil {
		log.Fatalf("❌ Failed to read runtime.json from %s: %v", desktop.DataDir(), err)
	}

	payload, _ := json.Marshal(map[string]string{
		"cmd":  cmd,
		"ssid": ssid,
	})

	baseURL := strings.TrimRight(rt.BaseURL, "/")
	if baseURL == "" {
		baseURL = fmt.Sprintf("http://%s", config.DefaultConfig().ListenAddr)
	}
	targetURL := baseURL + "/api/action"
	req, err := http.NewRequest(http.MethodPost, targetURL, bytes.NewReader(payload))
	if err != nil {
		log.Fatalf("❌ Failed to build action request: %v", err)
	}
	req.Header.Set("Content-Type", "application/json")
	req.Header.Set("Authorization", "Bearer "+rt.Token)

	client := &http.Client{Timeout: 5 * time.Second}
	resp, err := client.Do(req)
	if err != nil {
		log.Fatalf("❌ Failed to forward action to daemon at %s: %v", targetURL, err)
	}
	defer resp.Body.Close()

	respBody, _ := io.ReadAll(resp.Body)
	if resp.StatusCode != http.StatusOK {
		log.Fatalf("❌ Daemon returned error status %d: %s", resp.StatusCode, string(respBody))
	}

	fmt.Printf("✅ Action '%s' executed successfully!\n", cmd)
}

func configureAutostart(value string) error {
	switch strings.ToLower(strings.TrimSpace(value)) {
	case "on":
		return desktop.SetAutostart(true)
	case "off":
		return desktop.SetAutostart(false)
	default:
		return fmt.Errorf("invalid -autostart value %q: expected 'on' or 'off'", value)
	}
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
