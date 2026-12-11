package main

import (
	"cmp"
	"crypto/rand"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"path/filepath"
	"strconv"
	"sync"
	"syscall"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/desktop"
	"github.com/DarkTama/TsundereRoute/internal/engine"
	"github.com/DarkTama/TsundereRoute/internal/history"
	"github.com/DarkTama/TsundereRoute/internal/i18n"
	"github.com/DarkTama/TsundereRoute/internal/notify"
	"github.com/DarkTama/TsundereRoute/internal/pingmon"
	"github.com/DarkTama/TsundereRoute/internal/probe"
	"github.com/DarkTama/TsundereRoute/internal/routing"
	"github.com/DarkTama/TsundereRoute/internal/securefs"
	"github.com/DarkTama/TsundereRoute/internal/server"
	"github.com/DarkTama/TsundereRoute/internal/trace"
	"github.com/DarkTama/TsundereRoute/internal/userconfig"
	"github.com/DarkTama/TsundereRoute/internal/wifi"
	"github.com/DarkTama/TsundereRoute/internal/winsvc"
)

type options struct {
	configPath     string
	configExplicit bool
	port           int
	primary        string
	secondary      string
}

// withPort replaces the port of addr when port is set.
func withPort(addr string, port int) string {
	if port <= 0 {
		return addr
	}
	host, _, err := net.SplitHostPort(addr)
	if err != nil {
		host = "127.0.0.1"
	}
	return net.JoinHostPort(host, strconv.Itoa(port))
}

// backendSpec is what differs between the service and the foreground mode.
type backendSpec struct {
	cfg        *config.Config
	listenAddr string
	save       func() error
	// runtimeDir receives runtime.json; secure restricts it.
	runtimeDir string
	secure     []func(path string) error
	// pingLogDirLocked forces the default ping log folder.
	pingLogDirLocked bool
	serverOpts       []server.Option
}

type backend struct {
	cfg        *config.Config
	engine     *engine.Engine
	pmon       *pingmon.Monitor
	tracer     *trace.Manager
	srv        *server.Server
	runtimeDir string
	done       chan error
	stopOnce   sync.Once
}

// startBackend builds and starts the engine, ping monitor and local API.
func startBackend(spec backendSpec) (*backend, error) {
	cfg := spec.cfg
	tokenBytes := make([]byte, 32)
	if _, err := rand.Read(tokenBytes); err != nil {
		return nil, fmt.Errorf("generate auth token: %w", err)
	}
	token := hex.EncodeToString(tokenBytes)

	hub := notify.NewHub()
	metricMgr := routing.NewMetricManager(cfg.PrimaryAdapter, cfg.SecondaryAdapter)
	wifiMgr := wifi.NewWifiManager()
	prober := probe.NewProber(cfg, metricMgr)
	eng := engine.NewEngine(cfg, metricMgr, wifiMgr, prober, hub)
	eng.SetHistory(history.NewTracker(spec.runtimeDir, history.WithSecureCallbacks(spec.secure...)))
	eng.SetOnModeChange(func(_ engine.Mode) {
		if err := spec.save(); err != nil {
			log.Printf("⚠️  Failed to save settings: %v", err)
		}
	})

	deps := pingmon.SystemDeps(func() string {
		c := cfg.Clone()
		return cmp.Or(c.PrimaryAdapter, c.SecondaryAdapter) // Wi-Fi-only: the Wi-Fi gateway
	})
	deps.WifiSignal = pingmon.WifiSignalFromManager(wifiMgr)
	deps.VPN = func() string {
		c := cfg.Clone()
		adapter := c.PrimaryAdapter
		if eng.Summary().ActiveLink == engine.LinkSecondary && c.SecondaryAdapter != "" {
			adapter = c.SecondaryAdapter
		}
		if st := prober.GetStats(adapter); st != nil && st.VPNDetected != "" {
			return st.VPNDetected
		}
		return ""
	}
	if spec.pingLogDirLocked {
		deps.NewLog = func(o pingmon.LogOptions) *pingmon.LogWriter {
			o.Dir = ""
			return pingmon.NewLogWriter(o)
		}
	}
	pmon := pingmon.New(deps)
	tracer := trace.New(trace.SystemDeps())

	opts := append([]server.Option{
		server.WithToken(token),
		server.WithVersion(version),
		server.WithListenAddr(spec.listenAddr),
		server.WithSaver(spec.save),
		server.WithNotifications(hub),
		server.WithTracer(tracer),
	}, spec.serverOpts...)
	srv := server.NewServer(cfg, "", eng, wifiMgr, pmon, opts...)

	// Take the port before publishing runtime.json.
	listener, err := srv.Listen()
	if err != nil {
		tracer.Close()
		pmon.Close()
		return nil, fmt.Errorf("listen on %s: %w", spec.listenAddr, err)
	}
	if err := server.WriteRuntimeFile(spec.runtimeDir, server.RuntimeInfo{
		BaseURL: fmt.Sprintf("http://%s", spec.listenAddr),
		Token:   token,
		PID:     os.Getpid(),
		Version: version,
	}, spec.secure...); err != nil {
		_ = listener.Close()
		tracer.Close()
		pmon.Close()
		return nil, fmt.Errorf("write runtime.json to %s: %w", spec.runtimeDir, err)
	}

	pm := cfg.PingMonSnapshot()
	pmon.Apply(pm)
	if pm.Autostart {
		pmon.Start()
	}
	eng.Start()

	b := &backend{cfg: cfg, engine: eng, pmon: pmon, tracer: tracer, srv: srv, runtimeDir: spec.runtimeDir, done: make(chan error, 1)}
	go func() {
		if err := srv.Serve(listener); err != nil && !errors.Is(err, http.ErrServerClosed) {
			b.done <- fmt.Errorf("API server: %w", err)
		}
	}()

	c := cfg.Clone()
	log.Printf("[TsundereRoute] Primary: %s | Secondary: %s | Interval: %dms | Targets: %v",
		c.PrimaryAdapter, c.SecondaryAdapter, c.ProbeIntervalMs, c.ProbeTargets)
	return b, nil
}

// apply makes a replaced config take effect.
func (b *backend) apply(userChanged bool) {
	b.engine.Reconfigure()
	pm := b.cfg.PingMonSnapshot()
	if !userChanged {
		b.pmon.Apply(pm)
		return
	}
	b.pmon.Stop()
	b.pmon.Apply(pm)
	if pm.Autostart {
		b.pmon.Start()
	}
}

// Stop restores route metrics and shuts everything down.
func (b *backend) Stop() {
	b.stopOnce.Do(func() {
		log.Println("[TsundereRoute] Shutting down and restoring route metrics...")
		server.RemoveRuntimeFile(b.runtimeDir)
		b.engine.Stop()
		b.tracer.Close()
		b.pmon.Close()
		_ = b.srv.Close()
	})
}

// serviceApp adapts the backend to the service control loop.
type serviceApp struct {
	*backend
	users *userconfig.Manager
}

// Done implements winsvc.App.
func (a *serviceApp) Done() <-chan error { return a.done }

// SessionChanged implements winsvc.App. A profile may not be ready right at
// logon, so a failed reload is retried.
func (a *serviceApp) SessionChanged() {
	for attempt := 1; ; attempt++ {
		err := a.users.Reload()
		if err == nil {
			return
		}
		log.Printf("⚠️  Could not load the user's settings (attempt %d): %v", attempt, err)
		if attempt == 5 {
			return
		}
		time.Sleep(2 * time.Second)
	}
}

func runService(opts options) {
	// Secure the data folder before writing anything into it.
	dataDir := securefs.DataDir()
	logDir := filepath.Join(dataDir, "logs")
	secureErr := securefs.SecureDir(dataDir)
	if secureErr == nil {
		secureErr = securefs.SecureDir(logDir)
	}
	if secureErr == nil {
		if logFile, _, err := desktop.OpenLogFile(logDir); err == nil {
			defer logFile.Close()
			log.SetOutput(logFile)
		}
	}

	var inst *desktop.SingleInstance
	err := winsvc.Run(func() (winsvc.App, error) {
		if secureErr != nil {
			return nil, fmt.Errorf("secure %s: %w", dataDir, secureErr)
		}
		log.Printf("TsundereRoute v%s service starting", version)
		var ok bool
		if inst, ok = desktop.AcquireSingleInstance(); !ok {
			return nil, errors.New("another TsundereRoute instance is already running")
		}

		cfg := config.DefaultConfig()
		users := userconfig.NewManager(userconfig.ConsoleResolver{}, cfg)
		users.OnLanguage(func(lang string) {
			if lang == "" {
				lang = desktop.SystemLanguage()
			}
			i18n.SetSystemDefault(lang)
		})
		i18n.SetSystemDefault(desktop.SystemLanguage())
		if err := users.Reload(); err != nil {
			log.Printf("⚠️  Starting with default settings: %v", err)
		}

		b, err := startBackend(backendSpec{
			cfg: cfg,
			// The service has one fixed address; per-user listen_addr is ignored.
			listenAddr:       withPort(config.DefaultConfig().ListenAddr, opts.port),
			save:             users.Save,
			runtimeDir:       dataDir,
			secure:           []func(string) error{securefs.SecureFile},
			pingLogDirLocked: true,
			serverOpts:       []server.Option{server.WithActiveUser(users.ActiveUserName)},
		})
		if err != nil {
			return nil, err
		}
		users.OnApply(b.apply)
		return &serviceApp{backend: b, users: users}, nil
	})
	inst.Release()
	if err != nil {
		log.Fatalf("❌ Service failed: %v", err)
	}
}

// runForeground runs the engine in the console for development.
func runForeground(opts options) {
	i18n.SetSystemDefault(desktop.SystemLanguage())

	inst, ok := desktop.AcquireSingleInstance()
	if !ok {
		fmt.Fprintln(os.Stderr, "TsundereRoute is already running (check the TsundereRoute Windows service).")
		os.Exit(1)
	}
	defer inst.Release()

	isAdmin := routing.IsElevated()
	dataDir := desktop.DataDir()
	if logFile, logPath, err := desktop.OpenLogFile(dataDir); err == nil {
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

	cfgPath := desktop.ResolveConfigPath(opts.configPath, opts.configExplicit)
	cfg, err := config.Load(cfgPath)
	if err != nil {
		log.Fatalf("❌ Error loading config from %s: %v", cfgPath, err)
	}
	cfg.ListenAddr = withPort(cfg.ListenAddr, opts.port)
	if opts.primary != "" {
		cfg.PrimaryAdapter = opts.primary
	}
	if opts.secondary != "" {
		cfg.SecondaryAdapter = opts.secondary
	}
	if !isAdmin {
		log.Println("⚠️  Running without Administrator privileges (monitoring only; route metric switching disabled).")
	}

	quit := make(chan struct{}, 1)
	requestQuit := func() {
		select {
		case quit <- struct{}{}:
		default:
		}
	}
	b, err := startBackend(backendSpec{
		cfg:        cfg,
		listenAddr: cfg.ListenAddr,
		save:       func() error { return config.Save(cfgPath, cfg) },
		runtimeDir: dataDir,
		serverOpts: []server.Option{server.WithOnQuit(requestQuit)},
	})
	if err != nil {
		log.Fatalf("❌ %v", err)
	}
	defer b.Stop()

	// Restore metrics on console close / logoff / system shutdown.
	routing.RegisterShutdownHook(b.Stop)

	sigCh := make(chan os.Signal, 1)
	signal.Notify(sigCh, os.Interrupt, syscall.SIGTERM)

	select {
	case sig := <-sigCh:
		log.Printf("[TsundereRoute] Received signal %v", sig)
	case <-quit:
	case err := <-b.done:
		log.Printf("❌ %v", err)
	}
}
