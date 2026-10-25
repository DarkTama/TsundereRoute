package server

import (
	"encoding/json"
	"fmt"
	"io"
	"log"
	"net/http"
	"strings"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/engine"
	"github.com/DarkTama/TsundereRoute/internal/wifi"
	"github.com/DarkTama/TsundereRoute/web"
)

// Server is the HTTP server for the TsundereRoute dashboard and API
type Server struct {
	cfg        *config.Config
	configPath string
	engine     *engine.Engine
	wifiMgr    *wifi.WifiManager
	httpServer *http.Server
}

// NewServer creates a new dashboard Server
func NewServer(cfg *config.Config, configPath string, eng *engine.Engine, wifiMgr *wifi.WifiManager) *Server {
	s := &Server{
		cfg:        cfg,
		configPath: configPath,
		engine:     eng,
		wifiMgr:    wifiMgr,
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
	mux.HandleFunc("/api/config", s.handleConfig)
	mux.HandleFunc("/api/wifi/profiles", s.handleWifiProfiles)
	mux.HandleFunc("/api/wifi/connect", s.handleWifiConnect)
	mux.HandleFunc("/api/events/clear", s.handleClearEvents)
	mux.HandleFunc("/api/events", s.handleSSE)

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
		w.Header().Set("Access-Control-Allow-Origin", "*")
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
	fmt.Fprintf(w, "data: %s\n\n", initialData)
	flusher.Flush()

	ticker := time.NewTicker(3 * time.Second)
	defer ticker.Stop()

	for {
		select {
		case <-r.Context().Done():
			return
		case <-subCh:
			data, err := json.Marshal(s.engine.GetStatus())
			if err == nil {
				fmt.Fprintf(w, "data: %s\n\n", data)
				flusher.Flush()
			}
		case <-ticker.C:
			// Periodic heartbeat & refresh
			data, err := json.Marshal(s.engine.GetStatus())
			if err == nil {
				fmt.Fprintf(w, "data: %s\n\n", data)
				flusher.Flush()
			}
		}
	}
}
