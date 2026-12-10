package main

import (
	"net/http"
	"net/http/httptest"
	"testing"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/server"
)

func TestQuitRunningInstance_NoRuntimeFile(t *testing.T) {
	dir := t.TempDir()
	if err := quitRunningInstance(dir, 500*time.Millisecond); err != nil {
		t.Fatalf("expected nil when runtime.json does not exist, got: %v", err)
	}
}

func TestQuitRunningInstance_SendsQuitAndWaitsForRemoval(t *testing.T) {
	dir := t.TempDir()
	const tok = "secret-quit-token"

	gotAuth := make(chan string, 1)
	ts := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/api/quit" || r.Method != http.MethodPost {
			w.WriteHeader(http.StatusNotFound)
			return
		}
		gotAuth <- r.Header.Get("Authorization")
		w.WriteHeader(http.StatusOK)
		_, _ = w.Write([]byte(`{"ok":true}`))
		go func() {
			time.Sleep(50 * time.Millisecond)
			server.RemoveRuntimeFile(dir)
		}()
	}))
	defer ts.Close()

	if err := server.WriteRuntimeFile(dir, server.RuntimeInfo{
		BaseURL: ts.URL,
		Token:   tok,
		PID:     0,
		Version: "1.0.0",
	}); err != nil {
		t.Fatalf("WriteRuntimeFile: %v", err)
	}

	if err := quitRunningInstance(dir, 2*time.Second); err != nil {
		t.Fatalf("quitRunningInstance: %v", err)
	}

	select {
	case auth := <-gotAuth:
		if auth != "Bearer "+tok {
			t.Fatalf("Authorization = %q, want %q", auth, "Bearer "+tok)
		}
	default:
		t.Fatal("expected /api/quit request to be sent")
	}
}

func TestQuitRunningInstance_TimesOutIfRuntimeNotRemoved(t *testing.T) {
	dir := t.TempDir()
	ts := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusOK)
		_, _ = w.Write([]byte(`{"ok":true}`))
	}))
	defer ts.Close()

	if err := server.WriteRuntimeFile(dir, server.RuntimeInfo{
		BaseURL: ts.URL,
		Token:   "tok",
		PID:     0,
		Version: "1.0.0",
	}); err != nil {
		t.Fatalf("WriteRuntimeFile: %v", err)
	}

	if err := quitRunningInstance(dir, 200*time.Millisecond); err == nil {
		t.Fatal("expected timeout error when runtime.json is not removed")
	}
}

func TestListenAddrWithPort(t *testing.T) {
	for _, tc := range []struct {
		addr string
		port int
		want string
	}{
		{"127.0.0.1:9099", 0, "127.0.0.1:9099"},
		{"127.0.0.1:9099", 9100, "127.0.0.1:9100"},
		{"garbage", 9100, "127.0.0.1:9100"},
	} {
		if got := withPort(tc.addr, tc.port); got != tc.want {
			t.Errorf("withPort(%q, %d) = %q, want %q", tc.addr, tc.port, got, tc.want)
		}
	}
}
