package server

import (
	"bufio"
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
	"github.com/DarkTama/TsundereRoute/internal/engine"
	"github.com/DarkTama/TsundereRoute/internal/icmp"
	"github.com/DarkTama/TsundereRoute/internal/notify"
	"github.com/DarkTama/TsundereRoute/internal/pingmon"
	"github.com/DarkTama/TsundereRoute/internal/probe"
	"github.com/DarkTama/TsundereRoute/internal/routing"
	"github.com/DarkTama/TsundereRoute/internal/wifi"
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

func authedReq(method, target, token string, body io.Reader) *http.Request {
	req := httptest.NewRequest(method, target, body)
	if token != "" {
		req.Header.Set("Authorization", "Bearer "+token)
	}
	return req
}

func TestServerAPIEndpoints(t *testing.T) {
	const testToken = "test-secret-token"
	cfg := config.DefaultConfig()
	prober := probe.NewProber(cfg, nil)
	eng := engine.NewEngine(cfg, nil, nil, prober)
	pmon := newTestPingMon()
	srv := NewServer(cfg, "", eng, nil, pmon, WithToken(testToken), WithVersion("1.0.0"))
	handler := srv.Handler()

	// 1. GET /api/status
	reqStatus := authedReq(http.MethodGet, "/api/status", testToken, nil)
	recStatus := httptest.NewRecorder()
	handler.ServeHTTP(recStatus, reqStatus)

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
	reqSwitch := authedReq(http.MethodPost, "/api/switch", testToken, bytes.NewBuffer(switchBody))
	recSwitch := httptest.NewRecorder()
	handler.ServeHTTP(recSwitch, reqSwitch)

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
	reqConfig := authedReq(http.MethodGet, "/api/config", testToken, nil)
	recConfig := httptest.NewRecorder()
	handler.ServeHTTP(recConfig, reqConfig)

	if recConfig.Code != http.StatusOK {
		t.Fatalf("expected /api/config to return 200, got %d", recConfig.Code)
	}

	// 4. Web UI routes are removed (GET / and GET /pingtracer return 404)
	reqRoot := httptest.NewRequest(http.MethodGet, "/", nil)
	recRoot := httptest.NewRecorder()
	handler.ServeHTTP(recRoot, reqRoot)

	if recRoot.Code != http.StatusNotFound {
		t.Fatalf("expected / to return 404, got %d", recRoot.Code)
	}

	reqTracer := httptest.NewRequest(http.MethodGet, "/pingtracer", nil)
	recTracer := httptest.NewRecorder()
	handler.ServeHTTP(recTracer, reqTracer)

	if recTracer.Code != http.StatusNotFound {
		t.Fatalf("expected /pingtracer to return 404, got %d", recTracer.Code)
	}

	// 5. PingMon GET /api/pingmon/status
	reqPmStatus := authedReq(http.MethodGet, "/api/pingmon/status", testToken, nil)
	recPmStatus := httptest.NewRecorder()
	handler.ServeHTTP(recPmStatus, reqPmStatus)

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
	reqPmStart := authedReq(http.MethodPost, "/api/pingmon/start", testToken, nil)
	recPmStart := httptest.NewRecorder()
	handler.ServeHTTP(recPmStart, reqPmStart)
	if recPmStart.Code != http.StatusOK {
		t.Fatalf("expected start 200, got %d", recPmStart.Code)
	}

	time.Sleep(150 * time.Millisecond)

	reqPmStop := authedReq(http.MethodPost, "/api/pingmon/stop", testToken, nil)
	recPmStop := httptest.NewRecorder()
	handler.ServeHTTP(recPmStop, reqPmStop)
	if recPmStop.Code != http.StatusOK {
		t.Fatalf("expected stop 200, got %d", recPmStop.Code)
	}

	// 7. PingMon GET /api/pingmon/history
	reqPmHist := authedReq(http.MethodGet, "/api/pingmon/history?target=1.1.1.1", testToken, nil)
	recPmHist := httptest.NewRecorder()
	handler.ServeHTTP(recPmHist, reqPmHist)
	if recPmHist.Code != http.StatusOK {
		t.Fatalf("expected history 200, got %d: %s", recPmHist.Code, recPmHist.Body.String())
	}
	var hist pingmon.HistoryData
	if err := json.NewDecoder(recPmHist.Body).Decode(&hist); err != nil {
		t.Fatalf("failed to decode history: %v", err)
	}
	if len(hist.Samples) == 0 {
		t.Fatalf("expected history samples for 1.1.1.1, got 0")
	}

	// 8. PingMon GET /api/pingmon/config and POST /api/pingmon/config
	reqPmCfg := authedReq(http.MethodGet, "/api/pingmon/config", testToken, nil)
	recPmCfg := httptest.NewRecorder()
	handler.ServeHTTP(recPmCfg, reqPmCfg)
	if recPmCfg.Code != http.StatusOK {
		t.Fatalf("expected pingmon config 200, got %d", recPmCfg.Code)
	}

	postCfgBody := []byte(`{"interval_ms": 2000, "timeout_ms": 1000, "source": "auto", "retention_min": 30, "stats_window_sec": 120, "log_mode": "off", "log_retention_days": 7, "log_max_mb": 50, "active_preset": "Default", "presets": [{"name": "Default", "targets": ["1.1.1.1"]}]}`)
	reqPmPostCfg := authedReq(http.MethodPost, "/api/pingmon/config", testToken, bytes.NewBuffer(postCfgBody))
	recPmPostCfg := httptest.NewRecorder()
	handler.ServeHTTP(recPmPostCfg, reqPmPostCfg)
	if recPmPostCfg.Code != http.StatusOK {
		t.Fatalf("expected pingmon post config 200, got %d: %s", recPmPostCfg.Code, recPmPostCfg.Body.String())
	}
	if pmon.Config().IntervalMs != 2000 {
		t.Errorf("expected interval_ms to update to 2000, got %d", pmon.Config().IntervalMs)
	}

	// 9. PingMon GET /api/pingmon/export.csv
	reqPmExport := authedReq(http.MethodGet, "/api/pingmon/export.csv", testToken, nil)
	recPmExport := httptest.NewRecorder()
	handler.ServeHTTP(recPmExport, reqPmExport)
	if recPmExport.Code != http.StatusOK {
		t.Fatalf("expected export.csv 200, got %d", recPmExport.Code)
	}
	csvContent := recPmExport.Body.String()
	if !strings.Contains(csvContent, "timestamp_rfc3339") || !strings.Contains(csvContent, "1.1.1.1") {
		t.Errorf("unexpected export.csv content: %s", csvContent)
	}

	// 10. PingMon Preset Save and Delete
	savePresetBody := []byte(`{"name": "Helldivers 2"}`)
	reqSavePreset := authedReq(http.MethodPost, "/api/pingmon/preset/save", testToken, bytes.NewBuffer(savePresetBody))
	recSavePreset := httptest.NewRecorder()
	handler.ServeHTTP(recSavePreset, reqSavePreset)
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
	reqDelDefault := authedReq(http.MethodPost, "/api/pingmon/preset/delete", testToken, bytes.NewBuffer(delDefaultBody))
	recDelDefault := httptest.NewRecorder()
	handler.ServeHTTP(recDelDefault, reqDelDefault)
	if recDelDefault.Code != http.StatusBadRequest {
		t.Fatalf("expected 400 when deleting Default, got %d", recDelDefault.Code)
	}

	// Delete custom preset
	delPresetBody := []byte(`{"name": "Helldivers 2"}`)
	reqDelPreset := authedReq(http.MethodPost, "/api/pingmon/preset/delete", testToken, bytes.NewBuffer(delPresetBody))
	recDelPreset := httptest.NewRecorder()
	handler.ServeHTTP(recDelPreset, reqDelPreset)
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

	// 11. Origin header blocked with 403 Forbidden
	csrfReq := authedReq(http.MethodPost, "/api/pingmon/start", testToken, nil)
	csrfReq.Header.Set("Origin", "http://malicious-site.com")
	csrfRec := httptest.NewRecorder()
	handler.ServeHTTP(csrfRec, csrfReq)
	if csrfRec.Code != http.StatusForbidden {
		t.Fatalf("expected 403 Forbidden for request with Origin header, got %d", csrfRec.Code)
	}

	// 12. /api/action testing
	actionSwitchReq := authedReq(http.MethodPost, "/api/action", testToken, bytes.NewBufferString(`{"cmd":"switch_secondary"}`))
	actionSwitchRec := httptest.NewRecorder()
	handler.ServeHTTP(actionSwitchRec, actionSwitchReq)
	if actionSwitchRec.Code != http.StatusOK {
		t.Fatalf("expected /api/action switch_secondary 200, got %d: %s", actionSwitchRec.Code, actionSwitchRec.Body.String())
	}

	actionIgnoreReq := authedReq(http.MethodPost, "/api/action", testToken, bytes.NewBufferString(`{"cmd":"ignore"}`))
	actionIgnoreRec := httptest.NewRecorder()
	handler.ServeHTTP(actionIgnoreRec, actionIgnoreReq)
	if actionIgnoreRec.Code != http.StatusOK {
		t.Fatalf("expected /api/action ignore 200, got %d: %s", actionIgnoreRec.Code, actionIgnoreRec.Body.String())
	}

	actionInvalidReq := authedReq(http.MethodPost, "/api/action", testToken, bytes.NewBufferString(`{"cmd":"unknown_cmd"}`))
	actionInvalidRec := httptest.NewRecorder()
	handler.ServeHTTP(actionInvalidRec, actionInvalidReq)
	if actionInvalidRec.Code != http.StatusBadRequest {
		t.Fatalf("expected /api/action unknown_cmd 400, got %d", actionInvalidRec.Code)
	}
}

func TestAuthMiddleware(t *testing.T) {
	const token = "deadbeef0123456789"
	cfg := config.DefaultConfig()
	prober := probe.NewProber(cfg, nil)
	eng := engine.NewEngine(cfg, nil, nil, prober)
	srv := NewServer(cfg, "", eng, nil, nil, WithToken(token), WithVersion("1.2.3"))
	handler := srv.Handler()

	// Missing token -> 401
	req := httptest.NewRequest(http.MethodGet, "/api/health", nil)
	rec := httptest.NewRecorder()
	handler.ServeHTTP(rec, req)
	if rec.Code != http.StatusUnauthorized {
		t.Fatalf("missing token: expected 401, got %d", rec.Code)
	}

	// Wrong token -> 401
	req = authedReq(http.MethodGet, "/api/summary", "wrong-token", nil)
	rec = httptest.NewRecorder()
	handler.ServeHTTP(rec, req)
	if rec.Code != http.StatusUnauthorized {
		t.Fatalf("wrong token: expected 401, got %d", rec.Code)
	}

	// Origin header present (even with valid token or localhost Origin) -> 403
	for _, origin := range []string{"http://localhost:3000", "http://127.0.0.1:9099", "https://evil.example"} {
		req = authedReq(http.MethodGet, "/api/health", token, nil)
		req.Header.Set("Origin", origin)
		rec = httptest.NewRecorder()
		handler.ServeHTTP(rec, req)
		if rec.Code != http.StatusForbidden {
			t.Fatalf("origin %q: expected 403, got %d", origin, rec.Code)
		}
	}

	// Right token without Origin -> 200
	req = authedReq(http.MethodGet, "/api/health", token, nil)
	rec = httptest.NewRecorder()
	handler.ServeHTTP(rec, req)
	if rec.Code != http.StatusOK {
		t.Fatalf("valid token: expected 200, got %d", rec.Code)
	}
}

func TestHealthAndSummaryEndpoints(t *testing.T) {
	const token = "tok"
	cfg := config.DefaultConfig()
	wifiMgr := wifi.NewWifiManager()
	wifiMgr.SetFetchers(
		func() ([]string, error) { return []string{"CafeWifi"}, nil },
		func(iface string) (string, string, error) { return "CafeWifi", "connected", nil },
	)
	prober := probe.NewProber(cfg, nil)
	eng := engine.NewEngine(cfg, nil, wifiMgr, prober)
	srv := NewServer(cfg, "", eng, wifiMgr, nil, WithToken(token), WithVersion("2.1.0"))
	handler := srv.Handler()

	// GET /api/health
	rec := httptest.NewRecorder()
	handler.ServeHTTP(rec, authedReq(http.MethodGet, "/api/health", token, nil))
	if rec.Code != http.StatusOK {
		t.Fatalf("health expected 200, got %d", rec.Code)
	}
	var health map[string]any
	if err := json.Unmarshal(rec.Body.Bytes(), &health); err != nil {
		t.Fatalf("decode health: %v", err)
	}
	if health["ok"] != true || health["version"] != "2.1.0" {
		t.Fatalf("unexpected health body: %#v", health)
	}
	if _, hasAdmin := health["is_admin"]; !hasAdmin {
		t.Fatalf("expected is_admin field in health response: %#v", health)
	}

	// GET /api/summary JSON field names
	rec = httptest.NewRecorder()
	handler.ServeHTTP(rec, authedReq(http.MethodGet, "/api/summary", token, nil))
	if rec.Code != http.StatusOK {
		t.Fatalf("summary expected 200, got %d", rec.Code)
	}
	var sumMap map[string]any
	if err := json.Unmarshal(rec.Body.Bytes(), &sumMap); err != nil {
		t.Fatalf("decode summary: %v", err)
	}
	expectedKeys := []string{
		"mode", "active_link", "failover_policy",
		"primary_name", "secondary_name",
		"primary_state", "secondary_state",
		"latency_ms", "pending", "active_ssid", "quote",
	}
	for _, k := range expectedKeys {
		if _, ok := sumMap[k]; !ok {
			t.Errorf("summary JSON missing expected key %q (body: %s)", k, rec.Body.String())
		}
	}
	if len(sumMap) != len(expectedKeys) {
		t.Errorf("unexpected extra keys in summary: got %d, want %d (%v)", len(sumMap), len(expectedKeys), sumMap)
	}
	if sumMap["active_ssid"] != "" {
		t.Errorf("expected active_ssid to be empty on primary link, got %v", sumMap["active_ssid"])
	}
}

func TestModeEndpoint(t *testing.T) {
	const token = "tok"
	tmpDir := t.TempDir()
	cfgPath := filepath.Join(tmpDir, "config.json")
	cfg := config.DefaultConfig()
	if err := config.Save(cfgPath, cfg); err != nil {
		t.Fatalf("save initial config: %v", err)
	}

	prober := probe.NewProber(cfg, nil)
	eng := engine.NewEngine(cfg, nil, nil, prober)
	srv := NewServer(cfg, cfgPath, eng, nil, nil, WithToken(token))
	handler := srv.Handler()

	// Invalid mode -> 400
	for _, body := range []string{`{"mode":"bogus"}`, `{"mode":"ethernet"}`, `{"mode":""}`, `not-json`} {
		rec := httptest.NewRecorder()
		handler.ServeHTTP(rec, authedReq(http.MethodPost, "/api/mode", token, strings.NewReader(body)))
		if rec.Code != http.StatusBadRequest {
			t.Fatalf("body %s: expected 400, got %d (%s)", body, rec.Code, rec.Body.String())
		}
	}

	// Valid mode -> 200 + summary body + persisted to disk
	rec := httptest.NewRecorder()
	handler.ServeHTTP(rec, authedReq(http.MethodPost, "/api/mode", token, strings.NewReader(`{"mode":"force_secondary"}`)))
	if rec.Code != http.StatusOK {
		t.Fatalf("expected 200, got %d: %s", rec.Code, rec.Body.String())
	}
	var sum engine.Summary
	if err := json.Unmarshal(rec.Body.Bytes(), &sum); err != nil {
		t.Fatalf("decode mode response: %v", err)
	}
	if sum.Mode != engine.ModeForceSecondary || sum.ActiveLink != engine.LinkSecondary {
		t.Fatalf("unexpected summary after POST /api/mode: %+v", sum)
	}

	reloaded, err := config.Load(cfgPath)
	if err != nil {
		t.Fatalf("reload config: %v", err)
	}
	if reloaded.Mode != "force_secondary" {
		t.Fatalf("expected persisted mode force_secondary, got %q", reloaded.Mode)
	}
}

func TestAdaptersEndpoint(t *testing.T) {
	const token = "tok"
	cfg := config.DefaultConfig()
	prober := probe.NewProber(cfg, nil)
	eng := engine.NewEngine(cfg, nil, nil, prober)

	mockAdapters := []routing.AdapterDetail{
		{
			Name:        "Ethernet",
			Description: "Realtek PCIe GbE",
			IfIndex:     10,
			OperStatus:  1,
			IPv4:        net.ParseIP("192.168.1.10"),
			IPv4s:       []net.IP{net.ParseIP("192.168.1.10"), net.ParseIP("192.168.1.11")},
			GatewayIPv4: net.ParseIP("192.168.1.1"),
			IfType:      6,
		},
		{
			Name:        "Wi-Fi",
			Description: "Intel Wi-Fi",
			IfIndex:     20,
			OperStatus:  2,
			IfType:      71,
		},
		{
			Name:              "vEthernet (Default Switch)",
			Description:       "Hyper-V Virtual Ethernet Adapter",
			IfIndex:           30,
			OperStatus:        1,
			IfType:            6,
			IsVirtualOrTunnel: true,
		},
		{
			Name:       "Loopback Pseudo-Interface 1",
			IfIndex:    1,
			OperStatus: 1,
			IPv4:       net.ParseIP("127.0.0.1"),
			IfType:     24,
		},
	}

	srv := NewServer(cfg, "", eng, nil, nil,
		WithToken(token),
		WithAdaptersProvider(func() ([]routing.AdapterDetail, error) {
			return mockAdapters, nil
		}),
	)
	rec := httptest.NewRecorder()
	srv.Handler().ServeHTTP(rec, authedReq(http.MethodGet, "/api/adapters", token, nil))
	if rec.Code != http.StatusOK {
		t.Fatalf("expected 200, got %d: %s", rec.Code, rec.Body.String())
	}

	var resp []adapterResponse
	if err := json.Unmarshal(rec.Body.Bytes(), &resp); err != nil {
		t.Fatalf("decode adapters: %v", err)
	}
	if len(resp) != 3 {
		t.Fatalf("expected 3 non-loopback adapters, got %d: %+v", len(resp), resp)
	}
	if resp[0].Virtual || resp[1].Virtual || !resp[2].Virtual {
		t.Errorf("virtual flag not passed through: %+v", resp)
	}
	if resp[0].Name != "Ethernet" || resp[0].Type != "ethernet" || resp[0].Status != "up" ||
		len(resp[0].IPv4) != 2 || resp[0].Gateway != "192.168.1.1" || !resp[0].IsPrimary || resp[0].IsSecondary {
		t.Errorf("unexpected primary adapter entry: %+v", resp[0])
	}
	if resp[1].Name != "Wi-Fi" || resp[1].Type != "wifi" || resp[1].Status != "down" ||
		resp[1].IPv4 == nil || len(resp[1].IPv4) != 0 || resp[1].Gateway != "" || resp[1].IsPrimary || !resp[1].IsSecondary {
		t.Errorf("unexpected secondary adapter entry: %+v", resp[1])
	}
}

func TestRuntimeFileRoundTrip(t *testing.T) {
	dir := t.TempDir()
	want := RuntimeInfo{
		BaseURL: "http://127.0.0.1:9099",
		Token:   "abcdef0123456789",
		PID:     4242,
		Version: "1.0.0",
	}

	if err := WriteRuntimeFile(dir, want); err != nil {
		t.Fatalf("WriteRuntimeFile: %v", err)
	}

	rawBytes, err := os.ReadFile(filepath.Join(dir, runtimeFileName))
	if err != nil {
		t.Fatalf("read raw runtime.json: %v", err)
	}
	var rawMap map[string]any
	if err := json.Unmarshal(rawBytes, &rawMap); err != nil {
		t.Fatalf("unmarshal raw runtime.json: %v", err)
	}
	for _, k := range []string{"base_url", "token", "pid", "version"} {
		if _, ok := rawMap[k]; !ok {
			t.Errorf("runtime.json missing key %q", k)
		}
	}

	got, err := ReadRuntimeFile(dir)
	if err != nil {
		t.Fatalf("ReadRuntimeFile: %v", err)
	}
	if got != want {
		t.Fatalf("round-trip mismatch: got %+v, want %+v", got, want)
	}

	// Overwrite atomically
	want.Token = "updated-token"
	if err := WriteRuntimeFile(dir, want); err != nil {
		t.Fatalf("WriteRuntimeFile overwrite: %v", err)
	}
	got2, err := ReadRuntimeFile(dir)
	if err != nil {
		t.Fatalf("ReadRuntimeFile after overwrite: %v", err)
	}
	if got2 != want {
		t.Fatalf("overwrite mismatch: got %+v, want %+v", got2, want)
	}

	RemoveRuntimeFile(dir)
	if _, err := os.Stat(filepath.Join(dir, runtimeFileName)); !os.IsNotExist(err) {
		t.Fatalf("expected runtime.json to be removed, stat err = %v", err)
	}
}

func TestSummaryStreamInitialEvent(t *testing.T) {
	const token = "stream-token"
	cfg := config.DefaultConfig()
	prober := probe.NewProber(cfg, nil)
	eng := engine.NewEngine(cfg, nil, nil, prober)
	srv := NewServer(cfg, "", eng, nil, nil, WithToken(token))

	ts := httptest.NewServer(srv.Handler())
	defer ts.Close()

	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()

	req, err := http.NewRequestWithContext(ctx, http.MethodGet, ts.URL+"/api/summary/stream", nil)
	if err != nil {
		t.Fatalf("NewRequest: %v", err)
	}
	req.Header.Set("Authorization", "Bearer "+token)

	resp, err := ts.Client().Do(req)
	if err != nil {
		t.Fatalf("Do stream request: %v", err)
	}
	defer resp.Body.Close()

	if resp.StatusCode != http.StatusOK {
		t.Fatalf("expected 200, got %d", resp.StatusCode)
	}
	if ct := resp.Header.Get("Content-Type"); !strings.Contains(ct, "text/event-stream") {
		t.Errorf("unexpected Content-Type %q", ct)
	}
	if cc := resp.Header.Get("Cache-Control"); cc != "no-cache" {
		t.Errorf("unexpected Cache-Control %q", cc)
	}

	reader := bufio.NewReader(resp.Body)
	var eventLine, dataLine string
	for {
		line, err := reader.ReadString('\n')
		if err != nil {
			t.Fatalf("read initial SSE event: %v", err)
		}
		line = strings.TrimRight(line, "\r\n")
		if line == "" {
			if eventLine != "" && dataLine != "" {
				break
			}
			continue
		}
		if strings.HasPrefix(line, "event: ") {
			eventLine = strings.TrimPrefix(line, "event: ")
		} else if strings.HasPrefix(line, "data: ") {
			dataLine = strings.TrimPrefix(line, "data: ")
		}
	}

	if eventLine != "summary" {
		t.Fatalf("expected event name 'summary', got %q", eventLine)
	}
	var sum engine.Summary
	if err := json.Unmarshal([]byte(dataLine), &sum); err != nil {
		t.Fatalf("invalid summary JSON in SSE data %q: %v", dataLine, err)
	}
	if sum.Mode != engine.ModeAuto || sum.PrimaryName != cfg.PrimaryAdapter {
		t.Fatalf("unexpected initial summary payload: %+v", sum)
	}

	// Trigger a mode change and confirm a follow-up summary event is pushed
	if err := eng.SetMode(engine.ModeForceSecondary); err != nil {
		t.Fatalf("SetMode: %v", err)
	}

	eventLine, dataLine = "", ""
	for {
		line, err := reader.ReadString('\n')
		if err != nil {
			t.Fatalf("read update SSE event: %v", err)
		}
		line = strings.TrimRight(line, "\r\n")
		if line == "" {
			if eventLine != "" && dataLine != "" {
				break
			}
			continue
		}
		if strings.HasPrefix(line, "event: ") {
			eventLine = strings.TrimPrefix(line, "event: ")
		} else if strings.HasPrefix(line, "data: ") {
			dataLine = strings.TrimPrefix(line, "data: ")
		}
	}

	var updated engine.Summary
	if err := json.Unmarshal([]byte(dataLine), &updated); err != nil {
		t.Fatalf("decode updated SSE summary: %v", err)
	}
	if updated.Mode != engine.ModeForceSecondary {
		t.Fatalf("expected updated mode force_secondary, got %s", updated.Mode)
	}
}

func TestQuitEndpoint(t *testing.T) {
	const token = "quit-token"
	cfg := config.DefaultConfig()
	prober := probe.NewProber(cfg, nil)
	eng := engine.NewEngine(cfg, nil, nil, prober)

	quitCalled := make(chan struct{}, 1)
	srv := NewServer(cfg, "", eng, nil, nil,
		WithToken(token),
		WithOnQuit(func() {
			select {
			case quitCalled <- struct{}{}:
			default:
			}
		}),
	)
	handler := srv.Handler()

	// Missing token -> 401
	recUnauth := httptest.NewRecorder()
	handler.ServeHTTP(recUnauth, httptest.NewRequest(http.MethodPost, "/api/quit", nil))
	if recUnauth.Code != http.StatusUnauthorized {
		t.Fatalf("unauthenticated POST /api/quit: expected 401, got %d", recUnauth.Code)
	}

	// Wrong method -> 405
	recMethod := httptest.NewRecorder()
	handler.ServeHTTP(recMethod, authedReq(http.MethodGet, "/api/quit", token, nil))
	if recMethod.Code != http.StatusMethodNotAllowed {
		t.Fatalf("GET /api/quit: expected 405, got %d", recMethod.Code)
	}

	// Authorized POST -> 200 {"ok": true} and triggers onQuit
	rec := httptest.NewRecorder()
	handler.ServeHTTP(rec, authedReq(http.MethodPost, "/api/quit", token, nil))
	if rec.Code != http.StatusOK {
		t.Fatalf("POST /api/quit: expected 200, got %d (%s)", rec.Code, rec.Body.String())
	}
	var body map[string]any
	if err := json.Unmarshal(rec.Body.Bytes(), &body); err != nil {
		t.Fatalf("decode /api/quit response: %v", err)
	}
	if body["ok"] != true {
		t.Fatalf("expected ok=true, got %#v", body)
	}

	select {
	case <-quitCalled:
	case <-time.After(1 * time.Second):
		t.Fatal("timed out waiting for onQuit callback")
	}
}

func TestSummaryStreamNotificationEvent(t *testing.T) {
	const token = "notify-token"
	cfg := config.DefaultConfig()
	prober := probe.NewProber(cfg, nil)
	eng := engine.NewEngine(cfg, nil, nil, prober)
	hub := notify.NewHub()
	srv := NewServer(cfg, "", eng, nil, nil, WithToken(token), WithNotifications(hub))

	ts := httptest.NewServer(srv.Handler())
	defer ts.Close()

	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, ts.URL+"/api/summary/stream", nil)
	if err != nil {
		t.Fatal(err)
	}
	req.Header.Set("Authorization", "Bearer "+token)
	resp, err := ts.Client().Do(req)
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()

	reader := bufio.NewReader(resp.Body)
	readEvent := func() (name, data string) {
		for {
			line, err := reader.ReadString('\n')
			if err != nil {
				t.Fatalf("read SSE: %v", err)
			}
			line = strings.TrimRight(line, "\r\n")
			switch {
			case line == "" && name != "" && data != "":
				return name, data
			case strings.HasPrefix(line, "event: "):
				name = strings.TrimPrefix(line, "event: ")
			case strings.HasPrefix(line, "data: "):
				data = strings.TrimPrefix(line, "data: ")
			}
		}
	}

	if name, _ := readEvent(); name != "summary" {
		t.Fatalf("first event = %q", name)
	}
	// The handler subscribes right after the first event, so publish repeatedly.
	stop := make(chan struct{})
	defer close(stop)
	go func() {
		for {
			_ = hub.Notify(notify.Notification{Kind: notify.KindFailover, Title: "t", Body: "b"})
			select {
			case <-stop:
				return
			case <-time.After(20 * time.Millisecond):
			}
		}
	}()
	name, data := readEvent()
	if name != "notification" || data != `{"kind":"failover","title":"t","body":"b"}` {
		t.Fatalf("event %q data %s", name, data)
	}
}

func TestHealthActiveUserAndQuitRefusedForService(t *testing.T) {
	const token = "svc-token"
	cfg := config.DefaultConfig()
	prober := probe.NewProber(cfg, nil)
	eng := engine.NewEngine(cfg, nil, nil, prober)
	srv := NewServer(cfg, "", eng, nil, nil, WithToken(token), WithActiveUser(func() string { return "ana" }))

	rec := httptest.NewRecorder()
	srv.Handler().ServeHTTP(rec, authedReq(http.MethodGet, "/api/health", token, nil))
	if !strings.Contains(rec.Body.String(), `"active_user":"ana"`) {
		t.Fatalf("health body: %s", rec.Body.String())
	}

	rec = httptest.NewRecorder()
	srv.Handler().ServeHTTP(rec, authedReq(http.MethodPost, "/api/quit", token, nil))
	if rec.Code != http.StatusForbidden {
		t.Fatalf("quit without handler: expected 403, got %d", rec.Code)
	}
}

func TestSavingConfigUpdatesRunningPingMonSettings(t *testing.T) {
	const testToken = "test-secret-token"
	cfg := config.DefaultConfig()
	eng := engine.NewEngine(cfg, nil, nil, probe.NewProber(cfg, nil))
	pmon := newTestPingMon()
	defer pmon.Close()
	srv := NewServer(cfg, filepath.Join(t.TempDir(), "tsundereroute.json"), eng, nil, pmon, WithToken(testToken))

	next := cfg.Clone()
	next.PingMon.HighPingMs = 250
	body, err := json.Marshal(next)
	if err != nil {
		t.Fatal(err)
	}
	rec := httptest.NewRecorder()
	srv.Handler().ServeHTTP(rec, authedReq(http.MethodPost, "/api/config", testToken, bytes.NewReader(body)))

	if rec.Code != http.StatusOK {
		t.Fatalf("POST /api/config = %d: %s", rec.Code, rec.Body.String())
	}
	if got := pmon.Config().HighPingMs; got != 250 {
		t.Fatalf("pingmon high_ping_ms after save = %d, want 250", got)
	}
}

func TestWifiOnlyConfigAndModeEndpoints(t *testing.T) {
	const testToken = "test-secret-token"
	cfg := config.DefaultConfig()
	eng := engine.NewEngine(cfg, nil, nil, probe.NewProber(cfg, nil))
	srv := NewServer(cfg, filepath.Join(t.TempDir(), "tsundereroute.json"), eng, nil, nil, WithToken(testToken))
	post := func(path string, body any) int {
		data, err := json.Marshal(body)
		if err != nil {
			t.Fatal(err)
		}
		rec := httptest.NewRecorder()
		srv.Handler().ServeHTTP(rec, authedReq(http.MethodPost, path, testToken, bytes.NewReader(data)))
		return rec.Code
	}

	next := cfg.Clone()
	next.PrimaryAdapter = ""
	if code := post("/api/config", next); code != http.StatusOK || cfg.Clone().PrimaryAdapter != "" {
		t.Fatalf("save without primary: code %d, primary %q", code, cfg.Clone().PrimaryAdapter)
	}
	if sum := eng.Summary(); !sum.WifiOnly || sum.ActiveLink != engine.LinkSecondary {
		t.Fatalf("summary: %+v", sum)
	}
	if code := post("/api/mode", map[string]string{"mode": "force_primary"}); code != http.StatusConflict {
		t.Fatalf("force primary without primary: code %d, want 409", code)
	}
}

func TestHistoryEndpointValidationAndPersistenceAcrossClearEvents(t *testing.T) {
	const testToken = "test-secret-token"
	cfg := config.DefaultConfig()
	eng := engine.NewEngine(cfg, nil, nil, probe.NewProber(cfg, nil))
	srv := NewServer(cfg, "", eng, nil, nil, WithToken(testToken))

	// Invalid days values -> 400
	for _, q := range []string{"?days=0", "?days=31", "?days=abc", "?days=-1"} {
		rec := httptest.NewRecorder()
		srv.Handler().ServeHTTP(rec, authedReq(http.MethodGet, "/api/history"+q, testToken, nil))
		if rec.Code != http.StatusBadRequest {
			t.Fatalf("GET /api/history%s: expected 400, got %d (%s)", q, rec.Code, rec.Body.String())
		}
	}

	// Wrong method -> 405
	rec := httptest.NewRecorder()
	srv.Handler().ServeHTTP(rec, authedReq(http.MethodPost, "/api/history", testToken, nil))
	if rec.Code != http.StatusMethodNotAllowed {
		t.Fatalf("POST /api/history: expected 405, got %d", rec.Code)
	}

	// Valid default (?days=7) -> 200 with 7 days
	rec = httptest.NewRecorder()
	srv.Handler().ServeHTTP(rec, authedReq(http.MethodGet, "/api/history", testToken, nil))
	if rec.Code != http.StatusOK {
		t.Fatalf("GET /api/history: expected 200, got %d (%s)", rec.Code, rec.Body.String())
	}
	var resp historyResponse
	if err := json.Unmarshal(rec.Body.Bytes(), &resp); err != nil {
		t.Fatalf("unmarshal history: %v", err)
	}
	if resp.Days != 7 || len(resp.History) != 7 {
		t.Fatalf("expected 7 days, got days=%d len=%d", resp.Days, len(resp.History))
	}

	// Clearing events must NOT clear history.
	if err := eng.ExecuteAction("switch_secondary", ""); err != nil {
		t.Fatal(err)
	}
	recClear := httptest.NewRecorder()
	srv.Handler().ServeHTTP(recClear, authedReq(http.MethodPost, "/api/events/clear", testToken, nil))
	if recClear.Code != http.StatusOK {
		t.Fatalf("POST /api/events/clear: expected 200, got %d", recClear.Code)
	}

	recAfter := httptest.NewRecorder()
	srv.Handler().ServeHTTP(recAfter, authedReq(http.MethodGet, "/api/history?days=1", testToken, nil))
	if recAfter.Code != http.StatusOK {
		t.Fatalf("GET /api/history?days=1: expected 200, got %d", recAfter.Code)
	}
	var after historyResponse
	if err := json.Unmarshal(recAfter.Body.Bytes(), &after); err != nil {
		t.Fatalf("unmarshal history after clear: %v", err)
	}
	if len(after.History) != 1 || after.History[0].Links[0].Failovers != 1 {
		t.Fatalf("expected failover count 1 to survive /api/events/clear, got %+v", after)
	}
}

func TestPingMonWifiSignalAPIAndStream(t *testing.T) {
	const testToken = "test-secret-token"
	cfg := config.DefaultConfig()
	eng := engine.NewEngine(cfg, nil, nil, probe.NewProber(cfg, nil))

	var connected atomic.Bool
	connected.Store(true)
	pmon := pingmon.New(pingmon.Deps{
		Pinger: icmp.PingerFunc(func(src, dst net.IP, ttl int, timeout time.Duration) icmp.Result {
			return icmp.Result{Status: icmp.StatusOK, RTT: 11.25}
		}),
		WifiSignal: func() (int, bool, error) {
			if !connected.Load() {
				return 0, false, nil
			}
			return 64, true, nil
		},
		Now: time.Now,
	})
	defer pmon.Close()

	pmCfg := config.DefaultPingMon()
	pmCfg.IntervalMs = 50
	pmCfg.LogMode = config.LogOff
	pmCfg.Presets = []config.PingPreset{{Name: "Default", Targets: []string{"1.1.1.1"}}}
	pmon.Apply(pmCfg)
	pmon.Start()

	srv := NewServer(cfg, filepath.Join(t.TempDir(), "tsundereroute.json"), eng, nil, pmon, WithToken(testToken))
	handler := srv.Handler()

	// Wait for at least one sample.
	deadline := time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) {
		if h, ok := pmon.History("1.1.1.1", 0); ok && len(h) > 0 {
			break
		}
		time.Sleep(15 * time.Millisecond)
	}

	// 1. /api/pingmon/status includes wifi_signal_percent when connected.
	recStatus := httptest.NewRecorder()
	handler.ServeHTTP(recStatus, authedReq(http.MethodGet, "/api/pingmon/status", testToken, nil))
	if recStatus.Code != http.StatusOK {
		t.Fatalf("status HTTP %d", recStatus.Code)
	}
	var statusBody map[string]any
	if err := json.Unmarshal(recStatus.Body.Bytes(), &statusBody); err != nil {
		t.Fatalf("decode status: %v", err)
	}
	if statusBody["wifi_signal_percent"] != float64(64) {
		t.Fatalf("expected status.wifi_signal_percent=64, got %v", statusBody["wifi_signal_percent"])
	}

	// 2. /api/pingmon/history returns 4-element tuple [t, rtt, status, 64] inside samples + vpn_changes.
	recHist := httptest.NewRecorder()
	handler.ServeHTTP(recHist, authedReq(http.MethodGet, "/api/pingmon/history?target=1.1.1.1", testToken, nil))
	if recHist.Code != http.StatusOK {
		t.Fatalf("history HTTP %d", recHist.Code)
	}
	var hist pingmon.HistoryData
	if err := json.Unmarshal(recHist.Body.Bytes(), &hist); err != nil {
		t.Fatalf("decode history: %v", err)
	}
	if len(hist.Samples) == 0 || len(hist.Samples[0]) != 4 || hist.Samples[0][3] != 64 {
		t.Fatalf("expected 4-element history tuple with signal 64, got %v", hist.Samples)
	}

	// 3. /api/pingmon/export.csv appends wifi_signal_percent and vpn columns at the end.
	recCSV := httptest.NewRecorder()
	handler.ServeHTTP(recCSV, authedReq(http.MethodGet, "/api/pingmon/export.csv", testToken, nil))
	if recCSV.Code != http.StatusOK {
		t.Fatalf("export.csv HTTP %d", recCSV.Code)
	}
	csvLines := strings.Split(strings.TrimSpace(recCSV.Body.String()), "\n")
	if len(csvLines) < 2 {
		t.Fatalf("expected header + rows in CSV, got:\n%s", recCSV.Body.String())
	}
	if !strings.HasSuffix(strings.TrimSpace(csvLines[0]), ",wifi_signal_percent,vpn") {
		t.Fatalf("expected CSV header to end with wifi_signal_percent,vpn, got %q", csvLines[0])
	}
	if !strings.HasSuffix(strings.TrimSpace(csvLines[1]), ",64,") {
		t.Fatalf("expected CSV row to end with ,64,, got %q", csvLines[1])
	}

	// 4. /api/pingmon/stream initial snapshot carries status.wifi_signal_percent.
	ts := httptest.NewServer(handler)
	defer ts.Close()

	reqStream, err := http.NewRequest(http.MethodGet, ts.URL+"/api/pingmon/stream", nil)
	if err != nil {
		t.Fatal(err)
	}
	reqStream.Header.Set("Authorization", "Bearer "+testToken)
	resp, err := ts.Client().Do(reqStream)
	if err != nil {
		t.Fatalf("stream GET failed: %v", err)
	}
	defer resp.Body.Close()

	buf := make([]byte, 4096)
	n, err := resp.Body.Read(buf)
	if err != nil && n == 0 {
		t.Fatalf("stream read failed: %v", err)
	}
	firstChunk := string(buf[:n])
	if !strings.Contains(firstChunk, `"wifi_signal_percent":64`) {
		t.Fatalf("expected stream payload to contain wifi_signal_percent:64, got %s", firstChunk)
	}

	// 5. When Wi-Fi disconnects, wifi_signal_percent is omitted and history tuples have 3 elements.
	pmon.Stop()
	connected.Store(false)
	pmon.Start()
	deadline = time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) {
		if h, ok := pmon.History("1.1.1.1", 0); ok && len(h) > 0 {
			break
		}
		time.Sleep(15 * time.Millisecond)
	}

	recStatusOff := httptest.NewRecorder()
	handler.ServeHTTP(recStatusOff, authedReq(http.MethodGet, "/api/pingmon/status", testToken, nil))
	if strings.Contains(recStatusOff.Body.String(), "wifi_signal_percent") {
		t.Fatalf("expected wifi_signal_percent to be omitted when disconnected, got %s", recStatusOff.Body.String())
	}

	recHistOff := httptest.NewRecorder()
	handler.ServeHTTP(recHistOff, authedReq(http.MethodGet, "/api/pingmon/history?target=1.1.1.1", testToken, nil))
	var histOff pingmon.HistoryData
	if err := json.Unmarshal(recHistOff.Body.Bytes(), &histOff); err != nil {
		t.Fatalf("decode history off: %v", err)
	}
	if len(histOff.Samples) == 0 || len(histOff.Samples[0]) != 3 {
		t.Fatalf("expected 3-element tuple when disconnected, got %v", histOff.Samples)
	}
}

func TestPingMonVPNApiAndStream(t *testing.T) {
	const testToken = "test-secret-token"
	cfg := config.DefaultConfig()
	metrics := routing.NewMetricManager(cfg.PrimaryAdapter, cfg.SecondaryAdapter)
	prober := probe.NewProber(cfg, metrics)
	eng := engine.NewEngine(cfg, metrics, nil, prober, notify.NewMockNotifier())

	var vpnActive atomic.Value
	vpnActive.Store("CloudflareWARP")

	pmon := pingmon.New(pingmon.Deps{
		Pinger: icmp.PingerFunc(func(src, dst net.IP, ttl int, timeout time.Duration) icmp.Result {
			return icmp.Result{Status: icmp.StatusOK, RTT: 9.0}
		}),
		VPN: func() string {
			v, _ := vpnActive.Load().(string)
			return v
		},
	})
	pmon.Apply(config.PingMonConfig{
		IntervalMs:     100,
		TimeoutMs:      100,
		Source:         "auto",
		RetentionMin:   10,
		StatsWindowSec: 60,
		LogMode:        config.LogOff,
		ActivePreset:   "test",
		Presets:        []config.PingPreset{{Name: "test", Targets: []string{"1.1.1.1"}}},
	})
	pmon.Start()
	defer pmon.Stop()

	deadline := time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) {
		if h, ok := pmon.History("1.1.1.1", 0); ok && len(h) > 0 {
			break
		}
		time.Sleep(15 * time.Millisecond)
	}

	srv := NewServer(cfg, filepath.Join(t.TempDir(), "tsundereroute.json"), eng, nil, pmon, WithToken(testToken))
	handler := srv.Handler()

	recHist := httptest.NewRecorder()
	handler.ServeHTTP(recHist, authedReq(http.MethodGet, "/api/pingmon/history?target=1.1.1.1", testToken, nil))
	var hist pingmon.HistoryData
	if err := json.Unmarshal(recHist.Body.Bytes(), &hist); err != nil {
		t.Fatalf("decode history: %v", err)
	}
	if len(hist.VPNChanges) != 1 || hist.VPNChanges[0].VPN != "CloudflareWARP" {
		t.Fatalf("expected initial vpn_changes [CloudflareWARP], got %+v", hist.VPNChanges)
	}

	recCSV := httptest.NewRecorder()
	handler.ServeHTTP(recCSV, authedReq(http.MethodGet, "/api/pingmon/export.csv", testToken, nil))
	csvLines := strings.Split(strings.TrimSpace(recCSV.Body.String()), "\n")
	if len(csvLines) < 2 || !strings.HasSuffix(strings.TrimSpace(csvLines[1]), ",CloudflareWARP") {
		t.Fatalf("expected CSV row to end with CloudflareWARP, got %v", csvLines)
	}

	ts := httptest.NewServer(handler)
	defer ts.Close()
	reqStream, _ := http.NewRequest(http.MethodGet, ts.URL+"/api/pingmon/stream", nil)
	reqStream.Header.Set("Authorization", "Bearer "+testToken)
	resp, err := ts.Client().Do(reqStream)
	if err != nil {
		t.Fatalf("stream GET failed: %v", err)
	}
	defer resp.Body.Close()

	buf := make([]byte, 4096)
	n, _ := resp.Body.Read(buf)
	if strings.Contains(string(buf[:n]), `"vpn_changes"`) {
		t.Fatalf("expected initial snapshot to omit vpn_changes, got %s", string(buf[:n]))
	}

	// Trigger transition after stream open and observe vpn_changes in delta.
	vpnActive.Store("Tailscale")
	pmon.Stop()
	pmon.Start()
	streamDeadline := time.Now().Add(3 * time.Second)
	var sawChange bool
	for time.Now().Before(streamDeadline) {
		n, err := resp.Body.Read(buf)
		if n > 0 && strings.Contains(string(buf[:n]), `"vpn_changes"`) && strings.Contains(string(buf[:n]), `"Tailscale"`) {
			sawChange = true
			break
		}
		if err != nil {
			break
		}
	}
	if !sawChange {
		t.Fatalf("expected SSE delta to emit vpn_changes for Tailscale")
	}
}

func TestWifiNetworksEndpoint(t *testing.T) {
	const testToken = "test-secret-token"
	cfg := config.DefaultConfig()
	eng := engine.NewEngine(cfg, nil, nil, probe.NewProber(cfg, nil))

	// 1. Success response shape
	wifiMgr := wifi.NewWifiManager()
	wifiMgr.SetNetworkScanner(func(iface string) ([]wifi.VisibleNetwork, error) {
		if iface != cfg.SecondaryAdapter {
			t.Errorf("expected iface %q, got %q", cfg.SecondaryAdapter, iface)
		}
		return []wifi.VisibleNetwork{
			{SSID: "Office_WiFi", SignalPercent: 86, HasProfile: true, Connected: true},
			{SSID: "Guest_WiFi", SignalPercent: 44, HasProfile: false, Connected: false},
		}, nil
	})
	srv := NewServer(cfg, "", eng, wifiMgr, nil, WithToken(testToken))
	rec := httptest.NewRecorder()
	srv.Handler().ServeHTTP(rec, authedReq(http.MethodGet, "/api/wifi/networks", testToken, nil))
	if rec.Code != http.StatusOK {
		t.Fatalf("GET /api/wifi/networks HTTP %d: %s", rec.Code, rec.Body.String())
	}

	var payload struct {
		Networks              []wifi.VisibleNetwork `json:"networks"`
		VisibilityUnavailable bool                  `json:"visibility_unavailable"`
		Reason                string                `json:"reason"`
	}
	if err := json.Unmarshal(rec.Body.Bytes(), &payload); err != nil {
		t.Fatalf("decode response: %v", err)
	}
	if payload.VisibilityUnavailable || payload.Reason != "" {
		t.Fatalf("expected visibility available, got unavailable=%v reason=%q", payload.VisibilityUnavailable, payload.Reason)
	}
	if len(payload.Networks) != 2 {
		t.Fatalf("expected 2 networks, got %d", len(payload.Networks))
	}
	if payload.Networks[0].SSID != "Office_WiFi" || payload.Networks[0].SignalPercent != 86 || !payload.Networks[0].HasProfile || !payload.Networks[0].Connected {
		t.Fatalf("unexpected network[0]: %+v", payload.Networks[0])
	}
	if payload.Networks[1].SSID != "Guest_WiFi" || payload.Networks[1].SignalPercent != 44 || payload.Networks[1].HasProfile || payload.Networks[1].Connected {
		t.Fatalf("unexpected network[1]: %+v", payload.Networks[1])
	}

	// 2. Location privacy denied -> visibility_unavailable: true, reason: location_denied
	wifiMgr.SetNetworkScanner(func(string) ([]wifi.VisibleNetwork, error) {
		return nil, wifi.ErrVisibilityDenied
	})
	recDenied := httptest.NewRecorder()
	srv.Handler().ServeHTTP(recDenied, authedReq(http.MethodGet, "/api/wifi/networks", testToken, nil))
	if recDenied.Code != http.StatusOK {
		t.Fatalf("GET /api/wifi/networks denied HTTP %d", recDenied.Code)
	}
	if err := json.Unmarshal(recDenied.Body.Bytes(), &payload); err != nil {
		t.Fatalf("decode denied response: %v", err)
	}
	if !payload.VisibilityUnavailable || payload.Reason != "location_denied" || len(payload.Networks) != 0 {
		t.Fatalf("unexpected denied payload: %+v", payload)
	}

	// 3. Generic scan failure -> visibility_unavailable: true, reason: unavailable
	wifiMgr.SetNetworkScanner(func(string) ([]wifi.VisibleNetwork, error) {
		return nil, errors.New("wlan service stopped")
	})
	recErr := httptest.NewRecorder()
	srv.Handler().ServeHTTP(recErr, authedReq(http.MethodGet, "/api/wifi/networks", testToken, nil))
	if err := json.Unmarshal(recErr.Body.Bytes(), &payload); err != nil {
		t.Fatalf("decode error response: %v", err)
	}
	if !payload.VisibilityUnavailable || payload.Reason != "unavailable" || len(payload.Networks) != 0 {
		t.Fatalf("unexpected error payload: %+v", payload)
	}

	// 4. Method not allowed
	recPost := httptest.NewRecorder()
	srv.Handler().ServeHTTP(recPost, authedReq(http.MethodPost, "/api/wifi/networks", testToken, nil))
	if recPost.Code != http.StatusMethodNotAllowed {
		t.Fatalf("POST /api/wifi/networks HTTP %d, want 405", recPost.Code)
	}
}

func TestConfigAdapterRenameReconfiguresEngine(t *testing.T) {
	const testToken = "test-secret-token"
	cfg := config.DefaultConfig()
	cfg.PrimaryAdapter = "FakePrimaryA"
	cfg.SecondaryAdapter = "FakeSecondaryA"
	eng := engine.NewEngine(cfg, nil, nil, probe.NewProber(cfg, nil))
	srv := NewServer(cfg, filepath.Join(t.TempDir(), "tsundereroute.json"), eng, nil, nil, WithToken(testToken))

	reconfigs := func() int {
		n := 0
		for _, ev := range eng.GetStatus().RecentEvents {
			if ev.Title == "Settings Loaded" {
				n++
			}
		}
		return n
	}
	save := func(mutate func(c *config.Config)) {
		next := cfg.Clone()
		mutate(next)
		data, err := json.Marshal(next)
		if err != nil {
			t.Fatal(err)
		}
		rec := httptest.NewRecorder()
		srv.Handler().ServeHTTP(rec, authedReq(http.MethodPost, "/api/config", testToken, bytes.NewReader(data)))
		if rec.Code != http.StatusOK {
			t.Fatalf("POST /api/config = %d: %s", rec.Code, rec.Body.String())
		}
	}

	save(func(c *config.Config) { c.PingMon.HighPingMs = 321 })
	if n := reconfigs(); n != 0 {
		t.Fatalf("unrelated change reconfigured the engine (%d)", n)
	}
	save(func(c *config.Config) { c.PrimaryAdapter = "FakePrimaryB" })
	if n := reconfigs(); n != 1 {
		t.Fatalf("primary rename: reconfigures = %d, want 1", n)
	}
	save(func(c *config.Config) { c.SecondaryAdapter = "FakeSecondaryB" })
	if n := reconfigs(); n != 2 {
		t.Fatalf("secondary rename: reconfigures = %d, want 2", n)
	}
}
