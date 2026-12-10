package main

import (
	"bytes"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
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
	"github.com/DarkTama/TsundereRoute/internal/wifi"
)

const version = "1.0.0"

const banner = `
  __     ___                     _                ____             _        
  \ \   / / |_ ___ _   _ _ __   __| | ___ _ __ ___ |  _ \ ___  _   _| |_ ___  
   \ \ / /| __/ __| | | | '_ \ / _` + "`" + ` |/ _ \ '__/ _ \| |_) / _ \| | | | __/ _ \ 
    \ V / | |_\__ \ |_| | | | | (_| |  __/ | |  __/|  _ < (_) | |_| | ||  __/ 
     \_/   \__|___/\__,_|_| |_|\__,_|\___|_|  \___||_| \_\___/ \__,_|\__\___| 
                                                                               
   🎀 "I-it's not like I wanted to use your mobile hotspot or anything, b-baka!
      Ethernet just went down...!"
`

func main() {
	configPathFlag := flag.String("config", config.DefaultConfigFileName, "Path to configuration file")
	portFlag := flag.Int("port", 0, "Override HTTP web dashboard port (e.g. 9099)")
	primaryFlag := flag.String("primary", "", "Override primary adapter name (e.g. 'Ethernet')")
	secondaryFlag := flag.String("secondary", "", "Override secondary adapter name (e.g. 'Wi-Fi')")
	actionFlag := flag.String("action", "", "Execute action command and forward to running daemon (e.g. 'switch_secondary', 'tsundereroute://action?cmd=switch_secondary')")
	versionFlag := flag.Bool("version", false, "Show version and exit")

	flag.Parse()

	if *versionFlag {
		fmt.Printf("TsundereRoute v%s (Windows Automatic Failover Router)\n", version)
		os.Exit(0)
	}

	// Ensure config file directory exists and load config
	cfgPath := *configPathFlag
	if !filepath.IsAbs(cfgPath) {
		cwd, err := os.Getwd()
		if err == nil {
			cfgPath = filepath.Join(cwd, cfgPath)
		}
	}

	cfg, err := config.Load(cfgPath)
	if err != nil {
		log.Fatalf("❌ Error loading config from %s: %v", cfgPath, err)
	}

	// Apply CLI overrides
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

	// Handle action command forwarding if -action flag is provided
	if *actionFlag != "" {
		cmd, ssid, err := notify.ParseAction(*actionFlag)
		if err != nil {
			log.Fatalf("❌ Invalid action argument %q: %v", *actionFlag, err)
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
			baseURL = fmt.Sprintf("http://%s", cfg.ListenAddr)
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
		os.Exit(0)
	}

	fmt.Print(banner)
	fmt.Printf(" Version: v%s\n\n", version)

	// Check Administrator privileges
	isAdmin := routing.IsElevated()
	if !isAdmin {
		fmt.Println("--------------------------------------------------------------------------------")
		fmt.Println("⚠️  WARNING: Running WITHOUT Administrator privileges!")
		fmt.Println("   Windows requires Administrator privileges to modify network interface metrics.")
		fmt.Println("   Health probing and Web Dashboard will function normally, but automatic route")
		fmt.Println("   metric failover will require running this executable as Administrator.")
		fmt.Println("--------------------------------------------------------------------------------")
		fmt.Println()
	} else {
		fmt.Println("🛡️  Running with Administrator privileges. Metric manipulation enabled.")
		fmt.Println()
	}

	// Initialize components
	if exePath, err := os.Executable(); err == nil {
		if err := notify.RegisterProtocol(exePath); err != nil {
			log.Printf("⚠️  Could not register 'tsundereroute://' protocol: %v", err)
		}
	}

	i18n.SetSystemDefault(desktop.SystemLanguage())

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

	srv := server.NewServer(cfg, cfgPath, eng, wifiMgr, pmon, server.WithToken(token), server.WithVersion(version))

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

	// Start engine & probing
	eng.Start()

	// Register console close / logoff / shutdown hook so metrics are restored on abrupt exit
	routing.RegisterShutdownHook(func() {
		server.RemoveRuntimeFile(dataDir)
		eng.Stop()
		pmon.Close()
	})

	// Handle graceful shutdown
	sigCh := make(chan os.Signal, 1)
	signal.Notify(sigCh, os.Interrupt, syscall.SIGTERM)

	go func() {
		sig := <-sigCh
		fmt.Printf("\n[TsundereRoute] Received signal %v. Cleaning up...\n", sig)
		fmt.Println("[TsundereRoute] \"Shutting down... N-not that I wanted to keep running for you anyway!\"")

		// Restore network metrics
		server.RemoveRuntimeFile(dataDir)
		eng.Stop()
		pmon.Close()
		_ = srv.Close()

		time.Sleep(500 * time.Millisecond)
		fmt.Println("[TsundereRoute] Original metrics restored. Goodbye, baka!")
		os.Exit(0)
	}()

	// Start Web Server
	fmt.Printf("[TsundereRoute] Primary Adapter:   %s\n", cfg.PrimaryAdapter)
	fmt.Printf("[TsundereRoute] Secondary Adapter: %s\n", cfg.SecondaryAdapter)
	fmt.Printf("[TsundereRoute] Probe Interval:    %dms (Targets: %v)\n", cfg.ProbeIntervalMs, cfg.ProbeTargets)
	fmt.Printf("[TsundereRoute] Web Dashboard:     http://%s\n\n", cfg.ListenAddr)

	if err := srv.Start(); err != nil && err != syscall.EINTR {
		log.Printf("Server exited: %v", err)
	}
}
