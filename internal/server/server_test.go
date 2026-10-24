package server

import (
	"bytes"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"testing"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/engine"
	"github.com/DarkTama/TsundereRoute/internal/probe"
)

func TestServerAPIEndpoints(t *testing.T) {
	cfg := config.DefaultConfig()
	prober := probe.NewProber(cfg, nil)
	eng := engine.NewEngine(cfg, nil, nil, prober)
	srv := NewServer(cfg, "", eng, nil)

	mux := http.NewServeMux()
	srv.registerRoutes(mux)

	// 1. GET /api/status
	reqStatus := httptest.NewRequest(http.MethodGet, "/api/status", nil)
	recStatus := httptest.NewRecorder()
	mux.ServeHTTP(recStatus, reqStatus)

	if recStatus.Code != http.StatusOK {
		t.Fatalf("expected /api/status to return 200, got %d", recStatus.Code)
	}

	var statusResp engine.EngineStatus
	if err := json.NewDecoder(recStatus.Body).Decode(&statusResp); err != nil {
		t.Fatalf("failed to decode /api/status response: %v", err)
	}
	if statusResp.Mode != engine.ModeAuto {
		t.Errorf("expected mode auto, got %s", statusResp.Mode)
	}

	// 2. POST /api/switch (force_secondary)
	switchBody := []byte(`{"mode": "force_secondary"}`)
	reqSwitch := httptest.NewRequest(http.MethodPost, "/api/switch", bytes.NewBuffer(switchBody))
	recSwitch := httptest.NewRecorder()
	mux.ServeHTTP(recSwitch, reqSwitch)

	if recSwitch.Code != http.StatusOK {
		t.Fatalf("expected /api/switch to return 200, got %d", recSwitch.Code)
	}

	var switchResp engine.EngineStatus
	if err := json.NewDecoder(recSwitch.Body).Decode(&switchResp); err != nil {
		t.Fatalf("failed to decode /api/switch response: %v", err)
	}
	if switchResp.Mode != engine.ModeForceSecondary {
		t.Errorf("expected mode force_secondary, got %s", switchResp.Mode)
	}

	// 3. GET /api/config
	reqConfig := httptest.NewRequest(http.MethodGet, "/api/config", nil)
	recConfig := httptest.NewRecorder()
	mux.ServeHTTP(recConfig, reqConfig)

	if recConfig.Code != http.StatusOK {
		t.Fatalf("expected /api/config to return 200, got %d", recConfig.Code)
	}

	// 4. Static asset check (GET /)
	reqRoot := httptest.NewRequest(http.MethodGet, "/", nil)
	recRoot := httptest.NewRecorder()
	mux.ServeHTTP(recRoot, reqRoot)

	if recRoot.Code != http.StatusOK {
		t.Fatalf("expected / to return 200, got %d", recRoot.Code)
	}
}
