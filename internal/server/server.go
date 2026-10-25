package server

import (
	"encoding/csv"
	"encoding/json"
	"fmt"
	"io"
	"log"
	"net/http"
	"strconv"
	"strings"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/engine"
	"github.com/DarkTama/TsundereRoute/internal/pingmon"
	"github.com/DarkTama/TsundereRoute/internal/wifi"
	"github.com/DarkTama/TsundereRoute/web"
)

// Server is the HTTP server for the TsundereRoute dashboard and API
type Server struct {
	cfg        *config.Config
	configPath string
	engine     *engine.Engine
	wifiMgr    *wifi.WifiManager
	pingmon    *pingmon.Monitor
	httpServer *http.Server
}

// NewServer creates a new dashboard Server
func NewServer(cfg *config.Config, configPath string, eng *engine.Engine, wifiMgr *wifi.WifiManager, pmon *pingmon.Monitor) *Server {
	s := &Server{
		cfg:        cfg,
		configPath: configPath,
		engine:     eng,
		wifiMgr:    wifiMgr,
		pingmon:    pmon,
	}

	mux := http.NewServeMux()
	s.registerRoutes(mux)

	s.httpServer = &http.Server{
		Addr:         cfg.ListenAddr,
		Handler:      s.corsMiddleware(mux),
		ReadTimeout:  15 * time.Second,
		WriteTimeout: 0, // 0 for SSE streaming
		IdleTimeout:  60 * time.Second,
	}

	return s
}

// Start starts listening on the configured address
func (s *Server) Start() error {
	log.Printf("🎀 TsundereRoute Dashboard listening on http://%s", s.cfg.ListenAddr)
	return s.httpServer.ListenAndServe()
}

// Close gracefully stops the server
func (s *Server) Close() error {
	return s.httpServer.Close()
}

func (s *Server) registerRoutes(mux *http.ServeMux) {
	// REST API
	mux.HandleFunc("/api/status", s.handleStatus)
	mux.HandleFunc("/api/switch", s.handleSwitch)
	mux.HandleFunc("/api/action", s.handleAction)
	mux.HandleFunc("/api/config", s.handleConfig)
	mux.HandleFunc("/api/wifi/profiles", s.handleWifiProfiles)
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

	// Embedded Static Assets
	webFS, err := web.GetFileSystem()
	if err != nil {
		log.Printf("Warning: failed to load embedded web FS: %v", err)
		return
	}

	fileServer := http.FileServer(webFS)
	mux.HandleFunc("/", func(w http.ResponseWriter, r *http.Request) {
		// If request is an API request that wasn't matched
		if strings.HasPrefix(r.URL.Path, "/api/") {
			http.NotFound(w, r)
			return
		}

		// Check if requesting existing static asset
		path := strings.TrimPrefix(r.URL.Path, "/")
		if path == "" {
			path = "index.html"
		} else if path == "pingtracer" || path == "pingtracer/" {
			path = "pingtracer.html"
			r.URL.Path = "/pingtracer.html"
		}

		f, openErr := webFS.Open(path)
		if openErr != nil {
			// SPA fallback to index.html
			r.URL.Path = "/"
		} else {
			_ = f.Close()
		}

		fileServer.ServeHTTP(w, r)
	})
}

func (s *Server) corsMiddleware(next http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		origin := r.Header.Get("Origin")

		// Allow requests with no Origin (direct browser navigation, same-origin, curl)
		// or matching localhost / 127.0.0.1
		isAllowed := origin == "" ||
			origin == "http://127.0.0.1" || origin == "http://localhost" ||
			strings.HasPrefix(origin, "http://127.0.0.1:") ||
			strings.HasPrefix(origin, "http://localhost:")

		// Block cross-origin mutating POST requests (CSRF protection)
		if r.Method == http.MethodPost && !isAllowed {
			http.Error(w, "Forbidden: Cross-origin POST not allowed", http.StatusForbidden)
			return
		}

		if isAllowed && origin != "" {
			w.Header().Set("Access-Control-Allow-Origin", origin)
		} else if origin == "" {
			w.Header().Set("Access-Control-Allow-Origin", "http://127.0.0.1")
		}

		w.Header().Set("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
		w.Header().Set("Access-Control-Allow-Headers", "Content-Type")

		if r.Method == http.MethodOptions {
			w.WriteHeader(http.StatusOK)
			return
		}

		next.ServeHTTP(w, r)
	})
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
		writeJSON(w, http.StatusInternalServerError, map[string]string{"error": err.Error()})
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

		var newCfg config.Config
		if err := json.Unmarshal(body, &newCfg); err != nil {
			writeJSON(w, http.StatusBadRequest, map[string]string{"error": fmt.Sprintf("invalid JSON: %v", err)})
			return
		}

		if err := s.cfg.UpdateFrom(&newCfg); err != nil {
			writeJSON(w, http.StatusBadRequest, map[string]string{"error": err.Error()})
			return
		}

		if s.configPath != "" {
			_ = config.Save(s.configPath, s.cfg)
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

	ticker := time.NewTicker(3 * time.Second)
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
	hist, ok := s.pingmon.History(target, since)
	if !ok {
		http.Error(w, "target not found", http.StatusNotFound)
		return
	}
	if hist == nil {
		hist = [][3]float64{}
	}
	writeJSON(w, http.StatusOK, hist)
}

type ssePingMonPayload struct {
	Delta  map[string][][3]float64 `json:"delta"`
	Status pingmon.Status          `json:"status"`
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

	cursors := make(map[string]int64)
	// Initial delta seeds cursors
	_ = s.pingmon.Delta(cursors)

	initialPayload := ssePingMonPayload{
		Delta:  map[string][][3]float64{},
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
			delta := s.pingmon.Delta(cursors)
			st := s.pingmon.Status()
			payload := ssePingMonPayload{
				Delta:  delta,
				Status: st,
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

		// Try unmarshaling as config.PingMonConfig directly
		var newCfg config.PingMonConfig
		if err := json.Unmarshal(body, &newCfg); err != nil {
			// If wrapped in {"pingmon": ...}
			var wrapper struct {
				PingMon config.PingMonConfig `json:"pingmon"`
			}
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
			if s.configPath != "" {
				_ = config.Save(s.configPath, s.cfg)
			}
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
		if s.configPath != "" {
			_ = config.Save(s.configPath, s.cfg)
		}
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
		if s.configPath != "" {
			_ = config.Save(s.configPath, s.cfg)
		}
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
