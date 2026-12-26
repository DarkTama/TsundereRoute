package server

import (
	"crypto/subtle"
	"encoding/csv"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"strconv"
	"strings"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/engine"
	"github.com/DarkTama/TsundereRoute/internal/history"
	"github.com/DarkTama/TsundereRoute/internal/notify"
	"github.com/DarkTama/TsundereRoute/internal/pingmon"
	"github.com/DarkTama/TsundereRoute/internal/routing"
	"github.com/DarkTama/TsundereRoute/internal/trace"
	"github.com/DarkTama/TsundereRoute/internal/wifi"
)

// Server is the HTTP server for the TsundereRoute local API.
type Server struct {
	cfg        *config.Config
	configPath string
	engine     *engine.Engine
	wifiMgr    *wifi.WifiManager
	pingmon    *pingmon.Monitor
	httpServer *http.Server
	token      string
	version    string
	adaptersFn func() ([]routing.AdapterDetail, error)
	onQuit     func()
	listenAddr string
	save       func() error
	activeUser func() string
	hub        *notify.Hub
	tracer     *trace.Manager
}

// Option configures optional Server settings.
type Option func(*Server)

// WithToken sets the required Bearer token for /api/* endpoints.
func WithToken(token string) Option {
	return func(s *Server) {
		s.token = token
	}
}

// WithVersion sets the backend version reported by /api/health.
func WithVersion(version string) Option {
	return func(s *Server) {
		s.version = version
	}
}

// WithAdaptersProvider overrides network adapter enumeration (for testing).
func WithAdaptersProvider(fn func() ([]routing.AdapterDetail, error)) Option {
	return func(s *Server) {
		s.adaptersFn = fn
	}
}

// WithOnQuit sets the callback invoked when POST /api/quit requests a clean shutdown.
func WithOnQuit(fn func()) Option {
	return func(s *Server) {
		s.onQuit = fn
	}
}

// WithListenAddr overrides the config's listen address.
func WithListenAddr(addr string) Option {
	return func(s *Server) {
		s.listenAddr = addr
	}
}

// WithSaver sets how config changes are persisted (default: write configPath).
func WithSaver(fn func() error) Option {
	return func(s *Server) {
		s.save = fn
	}
}

// WithActiveUser reports whose settings are in use, for /api/health.
func WithActiveUser(fn func() string) Option {
	return func(s *Server) {
		s.activeUser = fn
	}
}

// WithNotifications streams the hub's notifications on /api/summary/stream.
func WithNotifications(hub *notify.Hub) Option {
	return func(s *Server) {
		s.hub = hub
	}
}

// WithTracer attaches the Traceroute / MTR manager for /api/trace/* endpoints.
func WithTracer(t *trace.Manager) Option {
	return func(s *Server) {
		s.tracer = t
	}
}

// NewServer creates a new local API Server.
func NewServer(cfg *config.Config, configPath string, eng *engine.Engine, wifiMgr *wifi.WifiManager, pmon *pingmon.Monitor, opts ...Option) *Server {
	s := &Server{
		cfg:        cfg,
		configPath: configPath,
		engine:     eng,
		wifiMgr:    wifiMgr,
		pingmon:    pmon,
		adaptersFn: routing.GetAdaptersAddressesNative,
	}
	for _, opt := range opts {
		if opt != nil {
			opt(s)
		}
	}
	if s.listenAddr == "" {
		s.listenAddr = cfg.ListenAddr
	}
	if s.save == nil {
		s.save = func() error {
			if s.configPath == "" || s.cfg == nil {
				return nil
			}
			return config.Save(s.configPath, s.cfg)
		}
	}

	mux := http.NewServeMux()
	s.registerRoutes(mux)

	s.httpServer = &http.Server{
		Addr:         s.listenAddr,
		Handler:      s.authMiddleware(mux),
		ReadTimeout:  15 * time.Second,
		WriteTimeout: 0, // 0 for SSE streaming
		IdleTimeout:  60 * time.Second,
	}

	return s
}

// Handler returns the root HTTP handler including auth middleware.
func (s *Server) Handler() http.Handler {
	return s.httpServer.Handler
}

// Listen opens the API port. Only loopback addresses are accepted.
func (s *Server) Listen() (net.Listener, error) {
	if !config.IsLoopbackAddr(s.listenAddr) {
		return nil, fmt.Errorf("refusing to listen on non-loopback address %q", s.listenAddr)
	}
	return net.Listen("tcp", s.listenAddr)
}

// Serve handles requests on l until Close.
func (s *Server) Serve(l net.Listener) error {
	log.Printf("🎀 TsundereRoute local API listening on http://%s", l.Addr())
	return s.httpServer.Serve(l)
}

// Close gracefully stops the server
func (s *Server) Close() error {
	return s.httpServer.Close()
}

func (s *Server) registerRoutes(mux *http.ServeMux) {
	// Native UI / Local API
	mux.HandleFunc("/api/health", s.handleHealth)
	mux.HandleFunc("/api/summary", s.handleSummary)
	mux.HandleFunc("/api/summary/stream", s.handleSummaryStream)
	mux.HandleFunc("/api/adapters", s.handleAdapters)
	mux.HandleFunc("/api/mode", s.handleMode)
	mux.HandleFunc("/api/quit", s.handleQuit)

	// REST API
	mux.HandleFunc("/api/status", s.handleStatus)
	mux.HandleFunc("/api/switch", s.handleSwitch)
	mux.HandleFunc("/api/action", s.handleAction)
	mux.HandleFunc("/api/config", s.handleConfig)
	mux.HandleFunc("/api/wifi/profiles", s.handleWifiProfiles)
	mux.HandleFunc("/api/wifi/networks", s.handleWifiNetworks)
	mux.HandleFunc("/api/wifi/connect", s.handleWifiConnect)
	mux.HandleFunc("/api/events/clear", s.handleClearEvents)
	mux.HandleFunc("/api/events", s.handleSSE)

	// PingMon API
	mux.HandleFunc("/api/pingmon/status", s.handlePingMonStatus)
	mux.HandleFunc("/api/pingmon/history", s.handlePingMonHistory)
	mux.HandleFunc("/api/pingmon/stream", s.handlePingMonStream)
	mux.HandleFunc("/api/pingmon/start", s.handlePingMonStart)
	mux.HandleFunc("/api/pingmon/stop", s.handlePingMonStop)
	mux.HandleFunc("/api/pingmon/config", s.handlePingMonConfig)
	mux.HandleFunc("/api/pingmon/preset/save", s.handlePingMonPresetSave)
	mux.HandleFunc("/api/pingmon/preset/delete", s.handlePingMonPresetDelete)
	mux.HandleFunc("/api/pingmon/export.csv", s.handlePingMonExportCSV)

	// Traceroute / MTR API
	mux.HandleFunc("/api/trace/start", s.handleTraceStart)
	mux.HandleFunc("/api/trace/stop", s.handleTraceStop)
	mux.HandleFunc("/api/trace/status", s.handleTraceStatus)
	mux.HandleFunc("/api/trace/stream", s.handleTraceStream)

	// Outage History API
	mux.HandleFunc("/api/history", s.handleHistory)
}

func (s *Server) authMiddleware(next http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if len(r.Header.Values("Origin")) > 0 {
			writeJSON(w, http.StatusForbidden, map[string]string{"error": "forbidden"})
			return
		}

		if r.URL.Path == "/api" || strings.HasPrefix(r.URL.Path, "/api/") {
			if !s.isAuthorized(r.Header.Get("Authorization")) {
				writeJSON(w, http.StatusUnauthorized, map[string]string{"error": "unauthorized"})
				return
			}
		}

		next.ServeHTTP(w, r)
	})
}

func (s *Server) isAuthorized(header string) bool {
	if s.token == "" {
		return false
	}
	const prefix = "Bearer "
	if len(header) <= len(prefix) || !strings.EqualFold(header[:len(prefix)], prefix) {
		return false
	}
	got := header[len(prefix):]
	return subtle.ConstantTimeCompare([]byte(got), []byte(s.token)) == 1
}

type adapterResponse struct {
	Name        string   `json:"name"`
	Description string   `json:"description"`
	Type        string   `json:"type"`
	Status      string   `json:"status"`
	IPv4        []string `json:"ipv4"`
	Gateway     string   `json:"gateway"`
	IsPrimary   bool     `json:"is_primary"`
	IsSecondary bool     `json:"is_secondary"`
	Virtual     bool     `json:"virtual"`
}

func adapterTypeString(ifType uint32) string {
	switch ifType {
	case 6: // IF_TYPE_ETHERNET_CSMACD
		return "ethernet"
	case 71: // IF_TYPE_IEEE80211
		return "wifi"
	default:
		return "other"
	}
}

func (s *Server) handleHealth(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeJSON(w, http.StatusMethodNotAllowed, map[string]string{"error": "method not allowed"})
		return
	}
	activeUser := ""
	if s.activeUser != nil {
		activeUser = s.activeUser()
	}
	writeJSON(w, http.StatusOK, map[string]any{
		"ok":          true,
		"version":     s.version,
		"is_admin":    routing.IsElevated(),
		"active_user": activeUser,
	})
}

func (s *Server) handleQuit(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		writeJSON(w, http.StatusMethodNotAllowed, map[string]string{"error": "method not allowed"})
		return
	}
	if s.onQuit == nil {
		writeJSON(w, http.StatusForbidden, map[string]string{"error": "the Windows service cannot be stopped through the API"})
		return
	}
	writeJSON(w, http.StatusOK, map[string]any{"ok": true})
	if f, ok := w.(http.Flusher); ok {
		f.Flush()
	}
	time.AfterFunc(25*time.Millisecond, s.onQuit)
}

func (s *Server) handleSummary(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeJSON(w, http.StatusMethodNotAllowed, map[string]string{"error": "method not allowed"})
		return
	}
	writeJSON(w, http.StatusOK, s.engine.Summary())
}

func (s *Server) handleSummaryStream(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeJSON(w, http.StatusMethodNotAllowed, map[string]string{"error": "method not allowed"})
		return
	}
	flusher, ok := w.(http.Flusher)
	if !ok {
		writeJSON(w, http.StatusInternalServerError, map[string]string{"error": "streaming unsupported"})
		return
	}

	w.Header().Set("Content-Type", "text/event-stream")
	w.Header().Set("Cache-Control", "no-cache")
	w.Header().Set("Connection", "keep-alive")
	w.Header().Set("X-Accel-Buffering", "no")

	subCh := s.engine.Subscribe()
	defer s.engine.Unsubscribe(subCh)

	lastSent := s.engine.Summary()
	if data, err := json.Marshal(lastSent); err == nil {
		fmt.Fprintf(w, "event: summary\ndata: %s\n\n", data)
		flusher.Flush()
	}
	lastLatencySent := time.Now()

	var notifications <-chan notify.Notification
	if s.hub != nil {
		ch, cancel := s.hub.Subscribe()
		defer cancel()
		notifications = ch
	}

	pingTicker := time.NewTicker(15 * time.Second)
	defer pingTicker.Stop()

	var latencyTimer *time.Timer
	var latencyTimerC <-chan time.Time
	pendingLatency := false
	defer func() {
		if latencyTimer != nil {
			latencyTimer.Stop()
		}
	}()

	sendSummary := func(sum engine.Summary) {
		data, err := json.Marshal(sum)
		if err != nil {
			return
		}
		fmt.Fprintf(w, "event: summary\ndata: %s\n\n", data)
		flusher.Flush()
		lastSent = sum
		pendingLatency = false
	}

	for {
		select {
		case <-r.Context().Done():
			return
		case n := <-notifications:
			if data, err := json.Marshal(n); err == nil {
				fmt.Fprintf(w, "event: notification\ndata: %s\n\n", data)
				flusher.Flush()
			}
		case <-subCh:
			cur := s.engine.Summary()
			nonLatencyChanged := cur.Mode != lastSent.Mode ||
				cur.ActiveLink != lastSent.ActiveLink ||
				cur.FailoverPolicy != lastSent.FailoverPolicy ||
				cur.PrimaryName != lastSent.PrimaryName ||
				cur.SecondaryName != lastSent.SecondaryName ||
				cur.PrimaryState != lastSent.PrimaryState ||
				cur.SecondaryState != lastSent.SecondaryState ||
				cur.Pending != lastSent.Pending ||
				cur.ActiveSSID != lastSent.ActiveSSID ||
				cur.Quote != lastSent.Quote
			latencyChanged := cur.LatencyMs != lastSent.LatencyMs

			if nonLatencyChanged {
				if latencyChanged {
					lastLatencySent = time.Now()
				}
				if latencyTimer != nil {
					latencyTimer.Stop()
					latencyTimer = nil
					latencyTimerC = nil
				}
				sendSummary(cur)
			} else if latencyChanged {
				elapsed := time.Since(lastLatencySent)
				if elapsed >= time.Second {
					lastLatencySent = time.Now()
					if latencyTimer != nil {
						latencyTimer.Stop()
						latencyTimer = nil
						latencyTimerC = nil
					}
					sendSummary(cur)
				} else {
					pendingLatency = true
					if latencyTimerC == nil {
						latencyTimer = time.NewTimer(time.Second - elapsed)
						latencyTimerC = latencyTimer.C
					}
				}
			}
		case <-latencyTimerC:
			latencyTimer = nil
			latencyTimerC = nil
			if pendingLatency {
				cur := s.engine.Summary()
				if cur != lastSent {
					lastLatencySent = time.Now()
					sendSummary(cur)
				} else {
					pendingLatency = false
				}
			}
		case <-pingTicker.C:
			fmt.Fprintf(w, ": ping\n\n")
			flusher.Flush()
		}
	}
}

func (s *Server) handleAdapters(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeJSON(w, http.StatusMethodNotAllowed, map[string]string{"error": "method not allowed"})
		return
	}

	adapters, err := s.adaptersFn()
	if err != nil {
		writeJSON(w, http.StatusInternalServerError, map[string]string{"error": err.Error()})
		return
	}

	cfg := s.cfg.Clone()
	out := make([]adapterResponse, 0, len(adapters))
	for _, a := range adapters {
		if a.IfType == 24 { // IF_TYPE_SOFTWARE_LOOPBACK
			continue
		}
		status := "down"
		if a.OperStatus == 1 {
			status = "up"
		}
		ipv4s := make([]string, 0, len(a.IPv4s))
		for _, ip := range a.IPv4s {
			if ip != nil {
				ipv4s = append(ipv4s, ip.String())
			}
		}
		if len(ipv4s) == 0 && a.IPv4 != nil {
			ipv4s = append(ipv4s, a.IPv4.String())
		}
		gw := ""
		if a.GatewayIPv4 != nil {
			gw = a.GatewayIPv4.String()
		}
		out = append(out, adapterResponse{
			Name:        a.Name,
			Description: a.Description,
			Type:        adapterTypeString(a.IfType),
			Status:      status,
			IPv4:        ipv4s,
			Gateway:     gw,
			IsPrimary:   strings.EqualFold(a.Name, cfg.PrimaryAdapter),
			IsSecondary: strings.EqualFold(a.Name, cfg.SecondaryAdapter),
			Virtual:     a.IsVirtualOrTunnel,
		})
	}

	writeJSON(w, http.StatusOK, out)
}

func (s *Server) handleMode(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		writeJSON(w, http.StatusMethodNotAllowed, map[string]string{"error": "method not allowed"})
		return
	}

	var req switchReq
	body, err := io.ReadAll(r.Body)
	if err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "invalid request body"})
		return
	}
	if err := json.Unmarshal(body, &req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "invalid json"})
		return
	}

	m := engine.Mode(req.Mode)
	switch m {
	case engine.ModeAuto, engine.ModeForcePrimary, engine.ModeForceSecondary:
	default:
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "invalid mode: expected 'auto', 'force_primary', or 'force_secondary'"})
		return
	}

	if err := s.engine.SetMode(m); err != nil {
		status := http.StatusInternalServerError
		if errors.Is(err, engine.ErrNoPrimary) {
			status = http.StatusConflict
		}
		writeJSON(w, status, map[string]string{"error": err.Error()})
		return
	}
	if err := s.save(); err != nil {
		writeJSON(w, http.StatusInternalServerError, map[string]string{"error": err.Error()})
		return
	}

	writeJSON(w, http.StatusOK, s.engine.Summary())
}

// persist saves best-effort; the change already applies in memory.
func (s *Server) persist() {
	if err := s.save(); err != nil {
		log.Printf("⚠️  Failed to save settings: %v", err)
	}
}

func writeJSON(w http.ResponseWriter, status int, data interface{}) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(data)
}

func (s *Server) handleStatus(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
		return
	}

	st := s.engine.GetStatus()
	writeJSON(w, http.StatusOK, st)
}

type switchReq struct {
	Mode string `json:"mode"`
}

type actionReq struct {
	Cmd  string `json:"cmd"`
	SSID string `json:"ssid"`
}

func (s *Server) handleAction(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
		return
	}

	body, err := io.ReadAll(r.Body)
	if err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "invalid request body"})
		return
	}

	var req actionReq
	if err := json.Unmarshal(body, &req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "invalid json"})
		return
	}

	if req.Cmd == "" {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "cmd cannot be empty"})
		return
	}

	if err := s.engine.ExecuteAction(req.Cmd, req.SSID); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": err.Error()})
		return
	}

	writeJSON(w, http.StatusOK, map[string]interface{}{
		"status":        "ok",
		"cmd":           req.Cmd,
		"engine_status": s.engine.GetStatus(),
	})
}

func (s *Server) handleSwitch(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
		return
	}

	var req switchReq
	body, err := io.ReadAll(r.Body)
	if err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "invalid request body"})
		return
	}

	if err := json.Unmarshal(body, &req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "invalid json"})
		return
	}

	var m engine.Mode
	switch strings.ToLower(req.Mode) {
	case "auto":
		m = engine.ModeAuto
	case "force_primary", "ethernet":
		m = engine.ModeForcePrimary
	case "force_secondary", "wifi", "wi-fi":
		m = engine.ModeForceSecondary
	default:
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "unknown mode, expected 'auto', 'force_primary', or 'force_secondary'"})
		return
	}

	if err := s.engine.SetMode(m); err != nil {
		status := http.StatusInternalServerError
		if errors.Is(err, engine.ErrNoPrimary) {
			status = http.StatusConflict
		}
		writeJSON(w, status, map[string]string{"error": err.Error()})
		return
	}

	writeJSON(w, http.StatusOK, s.engine.GetStatus())
}

func (s *Server) handleConfig(w http.ResponseWriter, r *http.Request) {
	switch r.Method {
	case http.MethodGet:
		writeJSON(w, http.StatusOK, s.cfg.Clone())

	case http.MethodPost:
		body, err := io.ReadAll(r.Body)
		if err != nil {
			writeJSON(w, http.StatusBadRequest, map[string]string{"error": "invalid request body"})
			return
		}

		// A client that omits tsundere_quotes or pingmon.high_ping_ms keeps the current value.
		cur := s.cfg.Clone()
		newCfg := config.Config{
			PrimaryAdapter: cur.PrimaryAdapter, // "" must be sent explicitly
			TsundereQuotes: cur.TsundereQuotes,
			PingMon:        config.PingMonConfig{HighPingMs: cur.PingMon.HighPingMs},
		}
		if err := json.Unmarshal(body, &newCfg); err != nil {
			writeJSON(w, http.StatusBadRequest, map[string]string{"error": fmt.Sprintf("invalid JSON: %v", err)})
			return
		}

		if err := s.cfg.UpdateFrom(&newCfg); err != nil {
			writeJSON(w, http.StatusBadRequest, map[string]string{"error": err.Error()})
			return
		}

		if err := s.save(); err != nil {
			writeJSON(w, http.StatusInternalServerError, map[string]string{"error": err.Error()})
			return
		}

		// Changing either adapter (including entering or leaving Wi-Fi-only mode) restores the
		// old adapters' metrics and backs up and applies the new ones right away.
		if upd := s.cfg.Clone(); cur.PrimaryAdapter != upd.PrimaryAdapter || cur.SecondaryAdapter != upd.SecondaryAdapter {
			s.engine.Reconfigure()
		}

		// Without this /api/pingmon/config keeps serving the old section, and the next
		// save from Ping Tracer would write it back. Sessions only restart if affected.
		if s.pingmon != nil {
			s.pingmon.Apply(s.cfg.PingMonSnapshot())
		}

		writeJSON(w, http.StatusOK, s.cfg.Clone())

	default:
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
	}
}

func (s *Server) handleWifiProfiles(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
		return
	}

	if s.wifiMgr == nil {
		writeJSON(w, http.StatusOK, []string{})
		return
	}

	profiles, err := s.wifiMgr.RefreshProfiles()
	if err != nil {
		writeJSON(w, http.StatusInternalServerError, map[string]string{"error": err.Error()})
		return
	}

	writeJSON(w, http.StatusOK, profiles)
}

type wifiNetworksResponse struct {
	Networks              []wifi.VisibleNetwork `json:"networks"`
	VisibilityUnavailable bool                  `json:"visibility_unavailable"`
	Reason                string                `json:"reason,omitempty"`
}

func (s *Server) handleWifiNetworks(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeJSON(w, http.StatusMethodNotAllowed, map[string]string{"error": "method not allowed"})
		return
	}

	if s.wifiMgr == nil {
		writeJSON(w, http.StatusOK, wifiNetworksResponse{
			Networks:              []wifi.VisibleNetwork{},
			VisibilityUnavailable: true,
			Reason:                "unavailable",
		})
		return
	}

	iface := ""
	if s.cfg != nil {
		iface = s.cfg.Clone().SecondaryAdapter
	}

	networks, err := s.wifiMgr.ScanVisibleNetworks(iface)
	if err != nil {
		reason := "unavailable"
		if errors.Is(err, wifi.ErrVisibilityDenied) {
			reason = "location_denied"
		}
		writeJSON(w, http.StatusOK, wifiNetworksResponse{
			Networks:              []wifi.VisibleNetwork{},
			VisibilityUnavailable: true,
			Reason:                reason,
		})
		return
	}

	if networks == nil {
		networks = []wifi.VisibleNetwork{}
	}
	writeJSON(w, http.StatusOK, wifiNetworksResponse{
		Networks: networks,
	})
}

type wifiConnectReq struct {
	Profile string `json:"profile"`
	SSID    string `json:"ssid"`
}

func (s *Server) handleWifiConnect(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
		return
	}

	if s.wifiMgr == nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "wifi manager not available"})
		return
	}

	var req wifiConnectReq
	body, err := io.ReadAll(r.Body)
	if err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "failed to read body"})
		return
	}

	if err := json.Unmarshal(body, &req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "invalid json"})
		return
	}

	target := req.Profile
	if target == "" {
		target = req.SSID
	}
	if target == "" {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "profile or ssid must be provided"})
		return
	}

	cfg := s.cfg.Clone()
	if err := s.wifiMgr.Connect(target, req.SSID, cfg.SecondaryAdapter); err != nil {
		writeJSON(w, http.StatusInternalServerError, map[string]string{"error": err.Error()})
		return
	}

	writeJSON(w, http.StatusOK, map[string]string{
		"status":  "ok",
		"message": fmt.Sprintf("Triggered connection to %s", target),
	})
}

func (s *Server) handleClearEvents(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
		return
	}

	s.engine.ClearEvents()
	writeJSON(w, http.StatusOK, map[string]string{"status": "cleared"})
}

func (s *Server) handleSSE(w http.ResponseWriter, r *http.Request) {
	flusher, ok := w.(http.Flusher)
	if !ok {
		http.Error(w, "Streaming unsupported", http.StatusInternalServerError)
		return
	}

	w.Header().Set("Content-Type", "text/event-stream")
	w.Header().Set("Cache-Control", "no-cache")
	w.Header().Set("Connection", "keep-alive")
	w.Header().Set("X-Accel-Buffering", "no")

	subCh := s.engine.Subscribe()
	defer s.engine.Unsubscribe(subCh)

	// Send initial status immediately
	initialData, _ := json.Marshal(s.engine.GetStatus())
	lastPayload := string(initialData)
	lastSent := time.Now()
	fmt.Fprintf(w, "data: %s\n\n", lastPayload)
	flusher.Flush()

	ticker := time.NewTicker(15 * time.Second)
	defer ticker.Stop()

	for {
		select {
		case <-r.Context().Done():
			return
		case <-subCh:
			// Coalesce rapid notifications (max ~1 push/s)
			elapsed := time.Since(lastSent)
			if elapsed < 1*time.Second {
				select {
				case <-r.Context().Done():
					return
				case <-time.After(1*time.Second - elapsed):
				}
			}

			st := s.engine.GetStatus()
			data, err := json.Marshal(st)
			if err == nil {
				payload := string(data)
				if payload != lastPayload {
					fmt.Fprintf(w, "data: %s\n\n", payload)
					flusher.Flush()
					lastPayload = payload
					lastSent = time.Now()
				}
			}
		case <-ticker.C:
			// Send heartbeat comment ping to keep connection alive without re-sending full status
			fmt.Fprintf(w, ": ping\n\n")
			flusher.Flush()
		}
	}
}

func (s *Server) handlePingMonStatus(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
		return
	}
	if s.pingmon == nil {
		http.Error(w, "pingmon not initialized", http.StatusServiceUnavailable)
		return
	}
	writeJSON(w, http.StatusOK, s.pingmon.Status())
}

func (s *Server) handlePingMonHistory(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
		return
	}
	if s.pingmon == nil {
		http.Error(w, "pingmon not initialized", http.StatusServiceUnavailable)
		return
	}
	target := r.URL.Query().Get("target")
	if target == "" {
		http.Error(w, "missing target parameter", http.StatusBadRequest)
		return
	}
	var since int64
	if sStr := r.URL.Query().Get("since"); sStr != "" {
		since, _ = strconv.ParseInt(sStr, 10, 64)
	}
	hist, ok := s.pingmon.HistoryWithVPN(target, since)
	if !ok {
		http.Error(w, "target not found", http.StatusNotFound)
		return
	}
	writeJSON(w, http.StatusOK, hist)
}

type ssePingMonPayload struct {
	Delta      map[string][][]float64 `json:"delta"`
	Status     pingmon.Status         `json:"status"`
	VPNChanges []pingmon.VPNChange    `json:"vpn_changes,omitempty"`
}

func (s *Server) handlePingMonStream(w http.ResponseWriter, r *http.Request) {
	flusher, ok := w.(http.Flusher)
	if !ok {
		http.Error(w, "Streaming unsupported", http.StatusInternalServerError)
		return
	}
	if s.pingmon == nil {
		http.Error(w, "pingmon not initialized", http.StatusServiceUnavailable)
		return
	}

	w.Header().Set("Content-Type", "text/event-stream")
	w.Header().Set("Cache-Control", "no-cache")
	w.Header().Set("Connection", "keep-alive")
	w.Header().Set("X-Accel-Buffering", "no")

	tracker := s.pingmon.NewDeltaTracker()

	initialPayload := ssePingMonPayload{
		Delta:  map[string][][]float64{},
		Status: s.pingmon.Status(),
	}
	initialData, _ := json.Marshal(initialPayload)
	fmt.Fprintf(w, "data: %s\n\n", initialData)
	flusher.Flush()

	ticker := time.NewTicker(1 * time.Second)
	defer ticker.Stop()

	for {
		select {
		case <-r.Context().Done():
			return
		case <-ticker.C:
			delta, vpnChanges := tracker.Next()
			st := s.pingmon.Status()
			payload := ssePingMonPayload{
				Delta:      delta,
				Status:     st,
				VPNChanges: vpnChanges,
			}
			data, err := json.Marshal(payload)
			if err == nil {
				fmt.Fprintf(w, "data: %s\n\n", data)
				flusher.Flush()
			}
		}
	}
}

func (s *Server) handlePingMonStart(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
		return
	}
	if s.pingmon == nil {
		http.Error(w, "pingmon not initialized", http.StatusServiceUnavailable)
		return
	}
	s.pingmon.Start()
	writeJSON(w, http.StatusOK, s.pingmon.Status())
}

func (s *Server) handlePingMonStop(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodPost {
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
		return
	}
	if s.pingmon == nil {
		http.Error(w, "pingmon not initialized", http.StatusServiceUnavailable)
		return
	}
	s.pingmon.Stop()
	writeJSON(w, http.StatusOK, s.pingmon.Status())
}

func (s *Server) handlePingMonConfig(w http.ResponseWriter, r *http.Request) {
	if s.pingmon == nil {
		http.Error(w, "pingmon not initialized", http.StatusServiceUnavailable)
		return
	}

	switch r.Method {
	case http.MethodGet:
		writeJSON(w, http.StatusOK, s.pingmon.Config())

	case http.MethodPost:
		body, err := io.ReadAll(r.Body)
		if err != nil {
			writeJSON(w, http.StatusBadRequest, map[string]string{"error": "invalid request body"})
			return
		}

		// A client that omits high_ping_ms keeps the current value.
		current := s.pingmon.Config()
		// Try unmarshaling as config.PingMonConfig directly
		newCfg := config.PingMonConfig{HighPingMs: current.HighPingMs}
		if err := json.Unmarshal(body, &newCfg); err != nil {
			// If wrapped in {"pingmon": ...}
			wrapper := struct {
				PingMon config.PingMonConfig `json:"pingmon"`
			}{PingMon: config.PingMonConfig{HighPingMs: current.HighPingMs}}
			if err2 := json.Unmarshal(body, &wrapper); err2 != nil {
				writeJSON(w, http.StatusBadRequest, map[string]string{"error": fmt.Sprintf("invalid JSON: %v", err)})
				return
			}
			newCfg = wrapper.PingMon
		}

		if err := newCfg.Validate(); err != nil {
			writeJSON(w, http.StatusBadRequest, map[string]string{"error": err.Error()})
			return
		}

		s.pingmon.Apply(newCfg)
		if s.cfg != nil {
			_ = s.cfg.SetPingMon(newCfg)
			s.persist()
		}

		writeJSON(w, http.StatusOK, s.pingmon.Config())

	default:
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
	}
}

func (s *Server) handlePingMonPresetSave(w http.ResponseWriter, r *http.Request) {
	if s.pingmon == nil {
		http.Error(w, "pingmon not initialized", http.StatusServiceUnavailable)
		return
	}
	if r.Method != http.MethodPost {
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
		return
	}

	var req struct {
		Name    string   `json:"name"`
		Targets []string `json:"targets,omitempty"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "invalid JSON body"})
		return
	}
	req.Name = strings.TrimSpace(req.Name)
	if req.Name == "" {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "preset name is required"})
		return
	}

	var newCfg config.PingMonConfig
	var err error
	if len(req.Targets) > 0 {
		newCfg, err = s.pingmon.SavePresetTargets(req.Name, req.Targets)
	} else {
		newCfg, err = s.pingmon.SavePreset(req.Name)
	}
	if err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": err.Error()})
		return
	}

	if s.cfg != nil {
		_ = s.cfg.SetPingMon(newCfg)
		s.persist()
	}

	writeJSON(w, http.StatusOK, newCfg)
}

func (s *Server) handlePingMonPresetDelete(w http.ResponseWriter, r *http.Request) {
	if s.pingmon == nil {
		http.Error(w, "pingmon not initialized", http.StatusServiceUnavailable)
		return
	}
	if r.Method != http.MethodPost {
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
		return
	}

	var req struct {
		Name string `json:"name"`
	}
	if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "invalid JSON body"})
		return
	}
	req.Name = strings.TrimSpace(req.Name)
	if req.Name == "" {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "preset name is required"})
		return
	}
	if strings.EqualFold(req.Name, "Default") {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": "cannot delete Default preset"})
		return
	}

	newCfg, err := s.pingmon.DeletePreset(req.Name)
	if err != nil {
		writeJSON(w, http.StatusBadRequest, map[string]string{"error": err.Error()})
		return
	}

	if s.cfg != nil {
		_ = s.cfg.SetPingMon(newCfg)
		s.persist()
	}

	writeJSON(w, http.StatusOK, newCfg)
}

func (s *Server) handlePingMonExportCSV(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		http.Error(w, "Method not allowed", http.StatusMethodNotAllowed)
		return
	}
	if s.pingmon == nil {
		http.Error(w, "pingmon not initialized", http.StatusServiceUnavailable)
		return
	}

	w.Header().Set("Content-Type", "text/csv; charset=utf-8")
	w.Header().Set("Content-Disposition", "attachment; filename=\"pingmon-export.csv\"")

	cw := csv.NewWriter(w)
	_ = cw.Write(pingmon.LogHeader)
	rows := s.pingmon.ExportRows()
	for _, row := range rows {
		_ = cw.Write(row)
	}
	cw.Flush()
}

type historyResponse struct {
	Days          int                `json:"days"`
	PrimaryName   string             `json:"primary_name"`
	SecondaryName string             `json:"secondary_name"`
	History       []history.DayEntry `json:"history"`
}

func (s *Server) handleHistory(w http.ResponseWriter, r *http.Request) {
	if r.Method != http.MethodGet {
		writeJSON(w, http.StatusMethodNotAllowed, map[string]string{"error": "method not allowed"})
		return
	}

	days := 7
	if raw := strings.TrimSpace(r.URL.Query().Get("days")); raw != "" {
		parsed, err := strconv.Atoi(raw)
		if err != nil || parsed < 1 || parsed > history.RetentionDays {
			writeJSON(w, http.StatusBadRequest, map[string]string{"error": "days must be between 1 and 30"})
			return
		}
		days = parsed
	}

	entries, primaryName, secondaryName := s.engine.HistorySnapshot(days)
	if entries == nil {
		entries = []history.DayEntry{}
	}
	writeJSON(w, http.StatusOK, historyResponse{
		Days:          days,
		PrimaryName:   primaryName,
		SecondaryName: secondaryName,
		History:       entries,
	})
}
