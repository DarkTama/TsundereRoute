package server

import (
	"bufio"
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
	"github.com/DarkTama/TsundereRoute/internal/probe"
	"github.com/DarkTama/TsundereRoute/internal/routing"
	"github.com/DarkTama/TsundereRoute/internal/trace"
)

func newTestTracer() *trace.Manager {
	return trace.New(trace.Deps{
		Pinger: icmp.PingerFunc(func(src, dst net.IP, ttl int, timeout time.Duration) icmp.Result {
			if ttl == 1 {
				return icmp.Result{Status: icmp.StatusTTLExpired, Addr: net.ParseIP("192.168.1.1").To4(), RTT: 1.5}
			}
			return icmp.Result{Status: icmp.StatusOK, Addr: dst, RTT: 12.0}
		}),
		LookupIPv4: func(ctx context.Context, host string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("1.1.1.1").To4()}, nil
		},
		Adapters: func() ([]routing.AdapterDetail, error) {
			return []routing.AdapterDetail{
				{
					Name:       "Ethernet",
					OperStatus: 1,
					IfType:     6,
					IPv4:       net.ParseIP("192.168.1.10").To4(),
					IPv4s:      []net.IP{net.ParseIP("192.168.1.10").To4()},
				},
			}, nil
		},
	}, trace.WithRoundInterval(5*time.Millisecond), trace.WithProbeTimeout(5*time.Millisecond))
}

func TestTraceAPIValidationAndLifecycle(t *testing.T) {
	const token = "trace-token"
	cfg := config.DefaultConfig()
	eng := engine.NewEngine(cfg, nil, nil, probe.NewProber(cfg, nil))
	tracer := newTestTracer()
	defer tracer.Close()
	srv := NewServer(cfg, "", eng, nil, nil, WithToken(token), WithTracer(tracer))
	handler := srv.Handler()

	// Auth check
	recUnauth := httptest.NewRecorder()
	handler.ServeHTTP(recUnauth, httptest.NewRequest(http.MethodGet, "/api/trace/status", nil))
	if recUnauth.Code != http.StatusUnauthorized {
		t.Fatalf("expected 401 without token, got %d", recUnauth.Code)
	}

	// Validation errors -> 400
	badBodies := []string{
		`{`,
		`{"target": ""}`,
		`{"target": "2001:4860:4860::8888"}`,
		`{"target": "999.999.999.999"}`,
		`{"target": "1.1.1.1", "max_hops": 65}`,
		`{"target": "1.1.1.1", "max_hops": -1}`,
		`{"target": "1.1.1.1", "adapters": ["NonExistent"]}`,
	}
	for _, body := range badBodies {
		rec := httptest.NewRecorder()
		handler.ServeHTTP(rec, authedReq(http.MethodPost, "/api/trace/start", token, strings.NewReader(body)))
		if rec.Code != http.StatusBadRequest {
			t.Errorf("POST /api/trace/start with %s: expected 400, got %d (%s)", body, rec.Code, rec.Body.String())
		}
	}

	// Valid start -> 200
	recStart := httptest.NewRecorder()
	handler.ServeHTTP(recStart, authedReq(http.MethodPost, "/api/trace/start", token, bytes.NewBufferString(`{"target":"1.1.1.1","adapters":["Ethernet"],"max_hops":20}`)))
	if recStart.Code != http.StatusOK {
		t.Fatalf("POST /api/trace/start expected 200, got %d (%s)", recStart.Code, recStart.Body.String())
	}
	var st trace.Status
	if err := json.NewDecoder(recStart.Body).Decode(&st); err != nil {
		t.Fatalf("decode start status: %v", err)
	}
	if !st.Running || st.Target != "1.1.1.1" || st.MaxHops != 20 || len(st.Sessions) != 1 {
		t.Fatalf("unexpected start status: %+v", st)
	}

	// Status endpoint -> 200
	time.Sleep(25 * time.Millisecond)
	recStatus := httptest.NewRecorder()
	handler.ServeHTTP(recStatus, authedReq(http.MethodGet, "/api/trace/status", token, nil))
	if recStatus.Code != http.StatusOK {
		t.Fatalf("GET /api/trace/status expected 200, got %d", recStatus.Code)
	}
	if err := json.NewDecoder(recStatus.Body).Decode(&st); err != nil {
		t.Fatalf("decode status: %v", err)
	}
	if st.Sessions[0].Rounds == 0 || len(st.Sessions[0].Hops) != 2 {
		t.Fatalf("expected rounds > 0 and 2 hops, got %+v", st.Sessions[0])
	}

	// Stop endpoint -> 200
	recStop := httptest.NewRecorder()
	handler.ServeHTTP(recStop, authedReq(http.MethodPost, "/api/trace/stop", token, nil))
	if recStop.Code != http.StatusOK {
		t.Fatalf("POST /api/trace/stop expected 200, got %d", recStop.Code)
	}
	if err := json.NewDecoder(recStop.Body).Decode(&st); err != nil {
		t.Fatalf("decode stop status: %v", err)
	}
	if st.Running {
		t.Fatalf("expected Running=false after stop")
	}
}

func TestTraceSSEStream(t *testing.T) {
	const token = "stream-token"
	cfg := config.DefaultConfig()
	eng := engine.NewEngine(cfg, nil, nil, probe.NewProber(cfg, nil))
	tracer := newTestTracer()
	defer tracer.Close()
	srv := NewServer(cfg, "", eng, nil, nil, WithToken(token), WithTracer(tracer))

	ts := httptest.NewServer(srv.Handler())
	defer ts.Close()

	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, ts.URL+"/api/trace/stream", nil)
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
			case line == "" && data != "":
				return name, data
			case strings.HasPrefix(line, "event: "):
				name = strings.TrimPrefix(line, "event: ")
			case strings.HasPrefix(line, "data: "):
				data = strings.TrimPrefix(line, "data: ")
			}
		}
	}

	name, data := readEvent()
	if name != "snapshot" {
		t.Fatalf("expected initial event 'snapshot', got %q", name)
	}
	var st trace.Status
	if err := json.Unmarshal([]byte(data), &st); err != nil {
		t.Fatalf("decode snapshot: %v", err)
	}
	if st.Running {
		t.Fatalf("expected initial stream snapshot Running=false")
	}

	// Trigger a trace and expect a snapshot event with Running=true.
	if _, err := tracer.Start(context.Background(), trace.StartRequest{Target: "1.1.1.1", MaxHops: 5}); err != nil {
		t.Fatal(err)
	}
	name, data = readEvent()
	if name != "snapshot" {
		t.Fatalf("expected event 'snapshot' after Start, got %q", name)
	}
	if err := json.Unmarshal([]byte(data), &st); err != nil {
		t.Fatalf("decode update snapshot: %v", err)
	}
	if !st.Running || st.Target != "1.1.1.1" {
		t.Fatalf("unexpected stream update: %+v", st)
	}
}
