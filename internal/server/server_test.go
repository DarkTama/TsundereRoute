package server

import (
	"bytes"
	"context"
	"encoding/json"
	"net"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/engine"
	"github.com/DarkTama/TsundereRoute/internal/icmp"
	"github.com/DarkTama/TsundereRoute/internal/pingmon"
	"github.com/DarkTama/TsundereRoute/internal/probe"
)

func newTestPingMon() *pingmon.Monitor {
	pinger := icmp.PingerFunc(func(src, dst net.IP, ttl int, timeout time.Duration) icmp.Result {
		return icmp.Result{Status: icmp.StatusOK, RTT: 15.0}
	})
	d := pingmon.Deps{
		Pinger: pinger,
		LookupIPv4: func(ctx context.Context, host string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("1.1.1.1").To4()}, nil
		},
		Now: time.Now,
	}
	m := pingmon.New(d)
	cfg := config.DefaultPingMon()
	cfg.Autostart = false
	cfg.IntervalMs = 100
	cfg.Presets = []config.PingPreset{{Name: "Default", Targets: []string{"1.1.1.1"}}}
	cfg.ActivePreset = "Default"
	m.Apply(cfg)
	return m
}

func TestServerAPIEndpoints(t *testing.T) {
	cfg := config.DefaultConfig()
	prober := probe.NewProber(cfg, nil)
	eng := engine.NewEngine(cfg, nil, nil, prober)
	pmon := newTestPingMon()
	srv := NewServer(cfg, "", eng, nil, pmon)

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

	// 4. Static asset check (GET / and GET /pingtracer)
	reqRoot := httptest.NewRequest(http.MethodGet, "/", nil)
	recRoot := httptest.NewRecorder()
	mux.ServeHTTP(recRoot, reqRoot)

	if recRoot.Code != http.StatusOK {
		t.Fatalf("expected / to return 200, got %d", recRoot.Code)
	}

	reqTracer := httptest.NewRequest(http.MethodGet, "/pingtracer", nil)
	recTracer := httptest.NewRecorder()
	mux.ServeHTTP(recTracer, reqTracer)

	if recTracer.Code != http.StatusOK {
		t.Fatalf("expected /pingtracer to return 200, got %d", recTracer.Code)
	}
	if !strings.Contains(recTracer.Body.String(), "Ping Tracer") {
		t.Errorf("expected /pingtracer to serve pingtracer.html, got: %s", recTracer.Body.String()[:100])
	}

	// 5. PingMon GET /api/pingmon/status
	reqPmStatus := httptest.NewRequest(http.MethodGet, "/api/pingmon/status", nil)
	recPmStatus := httptest.NewRecorder()
	mux.ServeHTTP(recPmStatus, reqPmStatus)

	if recPmStatus.Code != http.StatusOK {
		t.Fatalf("expected /api/pingmon/status to return 200, got %d", recPmStatus.Code)
	}
	var pmStatus pingmon.Status
	if err := json.NewDecoder(recPmStatus.Body).Decode(&pmStatus); err != nil {
		t.Fatalf("failed to decode pingmon status: %v", err)
	}
	if pmStatus.Preset != "Default" {
		t.Errorf("expected preset Default, got %s", pmStatus.Preset)
	}

	// 6. PingMon POST /api/pingmon/start and /stop
	reqPmStart := httptest.NewRequest(http.MethodPost, "/api/pingmon/start", nil)
	recPmStart := httptest.NewRecorder()
	mux.ServeHTTP(recPmStart, reqPmStart)
	if recPmStart.Code != http.StatusOK {
		t.Fatalf("expected start 200, got %d", recPmStart.Code)
	}

	time.Sleep(150 * time.Millisecond)

	reqPmStop := httptest.NewRequest(http.MethodPost, "/api/pingmon/stop", nil)
	recPmStop := httptest.NewRecorder()
	mux.ServeHTTP(recPmStop, reqPmStop)
	if recPmStop.Code != http.StatusOK {
		t.Fatalf("expected stop 200, got %d", recPmStop.Code)
	}

	// 7. PingMon GET /api/pingmon/history
	reqPmHist := httptest.NewRequest(http.MethodGet, "/api/pingmon/history?target=1.1.1.1", nil)
	recPmHist := httptest.NewRecorder()
	mux.ServeHTTP(recPmHist, reqPmHist)
	if recPmHist.Code != http.StatusOK {
		t.Fatalf("expected history 200, got %d: %s", recPmHist.Code, recPmHist.Body.String())
	}
	var hist [][3]float64
	if err := json.NewDecoder(recPmHist.Body).Decode(&hist); err != nil {
		t.Fatalf("failed to decode history: %v", err)
	}
	if len(hist) == 0 {
		t.Fatalf("expected history samples for 1.1.1.1, got 0")
	}

	// 8. PingMon GET /api/pingmon/config and POST /api/pingmon/config
	reqPmCfg := httptest.NewRequest(http.MethodGet, "/api/pingmon/config", nil)
	recPmCfg := httptest.NewRecorder()
	mux.ServeHTTP(recPmCfg, reqPmCfg)
	if recPmCfg.Code != http.StatusOK {
		t.Fatalf("expected pingmon config 200, got %d", recPmCfg.Code)
	}

	postCfgBody := []byte(`{"interval_ms": 2000, "timeout_ms": 1000, "source": "auto", "retention_min": 30, "stats_window_sec": 120, "log_mode": "off", "log_retention_days": 7, "log_max_mb": 50, "active_preset": "Default", "presets": [{"name": "Default", "targets": ["1.1.1.1"]}]}`)
	reqPmPostCfg := httptest.NewRequest(http.MethodPost, "/api/pingmon/config", bytes.NewBuffer(postCfgBody))
	recPmPostCfg := httptest.NewRecorder()
	mux.ServeHTTP(recPmPostCfg, reqPmPostCfg)
	if recPmPostCfg.Code != http.StatusOK {
		t.Fatalf("expected pingmon post config 200, got %d: %s", recPmPostCfg.Code, recPmPostCfg.Body.String())
	}
	if pmon.Config().IntervalMs != 2000 {
		t.Errorf("expected interval_ms to update to 2000, got %d", pmon.Config().IntervalMs)
	}

	// 9. PingMon GET /api/pingmon/export.csv
	reqPmExport := httptest.NewRequest(http.MethodGet, "/api/pingmon/export.csv", nil)
	recPmExport := httptest.NewRecorder()
	mux.ServeHTTP(recPmExport, reqPmExport)
	if recPmExport.Code != http.StatusOK {
		t.Fatalf("expected export.csv 200, got %d", recPmExport.Code)
	}
	csvContent := recPmExport.Body.String()
	if !strings.Contains(csvContent, "timestamp_rfc3339") || !strings.Contains(csvContent, "1.1.1.1") {
		t.Errorf("unexpected export.csv content: %s", csvContent)
	}

	// 10. PingMon Preset Save and Delete
	savePresetBody := []byte(`{"name": "Helldivers 2"}`)
	reqSavePreset := httptest.NewRequest(http.MethodPost, "/api/pingmon/preset/save", bytes.NewBuffer(savePresetBody))
	recSavePreset := httptest.NewRecorder()
	mux.ServeHTTP(recSavePreset, reqSavePreset)
	if recSavePreset.Code != http.StatusOK {
		t.Fatalf("expected /api/pingmon/preset/save 200, got %d: %s", recSavePreset.Code, recSavePreset.Body.String())
	}
	var saveResp config.PingMonConfig
	if err := json.NewDecoder(recSavePreset.Body).Decode(&saveResp); err != nil {
		t.Fatalf("failed to decode preset save response: %v", err)
	}
	if saveResp.ActivePreset != "Helldivers 2" {
		t.Fatalf("expected active_preset 'Helldivers 2', got %s", saveResp.ActivePreset)
	}

	// Deleting Default should return 400
	delDefaultBody := []byte(`{"name": "Default"}`)
	reqDelDefault := httptest.NewRequest(http.MethodPost, "/api/pingmon/preset/delete", bytes.NewBuffer(delDefaultBody))
	recDelDefault := httptest.NewRecorder()
	mux.ServeHTTP(recDelDefault, reqDelDefault)
	if recDelDefault.Code != http.StatusBadRequest {
		t.Fatalf("expected 400 when deleting Default, got %d", recDelDefault.Code)
	}

	// Delete custom preset
	delPresetBody := []byte(`{"name": "Helldivers 2"}`)
	reqDelPreset := httptest.NewRequest(http.MethodPost, "/api/pingmon/preset/delete", bytes.NewBuffer(delPresetBody))
	recDelPreset := httptest.NewRecorder()
	mux.ServeHTTP(recDelPreset, reqDelPreset)
	if recDelPreset.Code != http.StatusOK {
		t.Fatalf("expected 200 when deleting preset, got %d: %s", recDelPreset.Code, recDelPreset.Body.String())
	}
	var delResp config.PingMonConfig
	if err := json.NewDecoder(recDelPreset.Body).Decode(&delResp); err != nil {
		t.Fatalf("failed to decode preset delete response: %v", err)
	}
	if delResp.ActivePreset != "Default" {
		t.Fatalf("expected active_preset reset to Default, got %s", delResp.ActivePreset)
	}

	// 11. CSRF check on corsMiddleware for POST
	handler := srv.corsMiddleware(mux)
	csrfReq := httptest.NewRequest(http.MethodPost, "/api/pingmon/start", nil)
	csrfReq.Header.Set("Origin", "http://malicious-site.com")
	csrfRec := httptest.NewRecorder()
	handler.ServeHTTP(csrfRec, csrfReq)
	if csrfRec.Code != http.StatusForbidden {
		t.Fatalf("expected 403 Forbidden for cross-origin POST, got %d", csrfRec.Code)
	}

	csrfPresetReq := httptest.NewRequest(http.MethodPost, "/api/pingmon/preset/save", bytes.NewBuffer(savePresetBody))
	csrfPresetReq.Header.Set("Origin", "http://malicious-site.com")
	csrfPresetRec := httptest.NewRecorder()
	handler.ServeHTTP(csrfPresetRec, csrfPresetReq)
	if csrfPresetRec.Code != http.StatusForbidden {
		t.Fatalf("expected 403 Forbidden for cross-origin preset save, got %d", csrfPresetRec.Code)
	}

	// 12. /api/action testing
	actionSwitchReq := httptest.NewRequest(http.MethodPost, "/api/action", bytes.NewBufferString(`{"cmd":"switch_secondary"}`))
	actionSwitchRec := httptest.NewRecorder()
	mux.ServeHTTP(actionSwitchRec, actionSwitchReq)
	if actionSwitchRec.Code != http.StatusOK {
		t.Fatalf("expected /api/action switch_secondary 200, got %d: %s", actionSwitchRec.Code, actionSwitchRec.Body.String())
	}

	actionIgnoreReq := httptest.NewRequest(http.MethodPost, "/api/action", bytes.NewBufferString(`{"cmd":"ignore"}`))
	actionIgnoreRec := httptest.NewRecorder()
	mux.ServeHTTP(actionIgnoreRec, actionIgnoreReq)
	if actionIgnoreRec.Code != http.StatusOK {
		t.Fatalf("expected /api/action ignore 200, got %d: %s", actionIgnoreRec.Code, actionIgnoreRec.Body.String())
	}

	actionInvalidReq := httptest.NewRequest(http.MethodPost, "/api/action", bytes.NewBufferString(`{"cmd":"unknown_cmd"}`))
	actionInvalidRec := httptest.NewRecorder()
	mux.ServeHTTP(actionInvalidRec, actionInvalidReq)
	if actionInvalidRec.Code != http.StatusBadRequest {
		t.Fatalf("expected /api/action unknown_cmd 400, got %d", actionInvalidRec.Code)
	}

	csrfActionReq := httptest.NewRequest(http.MethodPost, "/api/action", bytes.NewBufferString(`{"cmd":"switch_secondary"}`))
	csrfActionReq.Header.Set("Origin", "http://malicious-site.com")
	csrfActionRec := httptest.NewRecorder()
	handler.ServeHTTP(csrfActionRec, csrfActionReq)
	if csrfActionRec.Code != http.StatusForbidden {
		t.Fatalf("expected 403 Forbidden for cross-origin action POST, got %d", csrfActionRec.Code)
	}
}
