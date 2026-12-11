package pingmon

import (
	"encoding/csv"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
)

func TestLogWriterModes(t *testing.T) {
	dir := t.TempDir()
	now := time.Date(2026, 10, 25, 12, 0, 0, 0, time.Local)

	lw := NewLogWriter(LogOptions{
		Dir:        dir,
		Mode:       config.LogFailures,
		FlushEvery: 50 * time.Millisecond,
		Now:        func() time.Time { return now },
	})

	// LogFailures: OK should be skipped, Timeout should be logged
	lw.Log(LogEntry{T: now, Target: "1.1.1.1", IP: "1.1.1.1", Source: "auto", Status: StatusOK, RTT: 15.5})
	lw.Log(LogEntry{T: now.Add(time.Second), Target: "8.8.8.8", IP: "8.8.8.8", Source: "auto", Status: StatusTimeout})
	lw.Close()

	files, err := os.ReadDir(dir)
	if err != nil {
		t.Fatalf("ReadDir failed: %v", err)
	}
	if len(files) != 1 {
		t.Fatalf("expected 1 log file, got %d", len(files))
	}
	content, err := os.ReadFile(filepath.Join(dir, files[0].Name()))
	if err != nil {
		t.Fatalf("ReadFile failed: %v", err)
	}
	lines := strings.Split(strings.TrimSpace(string(content)), "\n")
	// Header + 1 timeout entry = 2 lines
	if len(lines) != 2 {
		t.Fatalf("expected 2 lines (header + 1 failure), got %d:\n%s", len(lines), string(content))
	}
	if !strings.Contains(lines[1], "8.8.8.8") || !strings.Contains(lines[1], "timeout") {
		t.Errorf("line does not contain expected failure: %s", lines[1])
	}

	// Test LogAll mode
	dir2 := t.TempDir()
	lw2 := NewLogWriter(LogOptions{
		Dir:        dir2,
		Mode:       config.LogAll,
		FlushEvery: 50 * time.Millisecond,
		Now:        func() time.Time { return now },
	})
	lw2.Log(LogEntry{T: now, Target: "1.1.1.1", IP: "1.1.1.1", Source: "auto", Status: StatusOK, RTT: 15.5})
	lw2.Log(LogEntry{T: now.Add(time.Second), Target: "8.8.8.8", IP: "8.8.8.8", Source: "auto", Status: StatusTimeout})
	lw2.Close()

	content2, err := os.ReadFile(filepath.Join(dir2, files[0].Name()))
	if err != nil {
		t.Fatalf("ReadFile failed: %v", err)
	}
	lines2 := strings.Split(strings.TrimSpace(string(content2)), "\n")
	if len(lines2) != 3 {
		t.Fatalf("expected 3 lines for LogAll (header + 2 entries), got %d:\n%s", len(lines2), string(content2))
	}

	// Test LogOff mode
	dir3 := t.TempDir()
	lw3 := NewLogWriter(LogOptions{
		Dir:        dir3,
		Mode:       config.LogOff,
		FlushEvery: 50 * time.Millisecond,
		Now:        func() time.Time { return now },
	})
	lw3.Log(LogEntry{T: now, Target: "8.8.8.8", IP: "8.8.8.8", Source: "auto", Status: StatusTimeout})
	lw3.Close()

	files3, _ := os.ReadDir(dir3)
	if len(files3) != 0 {
		t.Fatalf("expected 0 files for LogOff, got %d", len(files3))
	}
}

func TestLogWriterCSVFormat(t *testing.T) {
	dir := t.TempDir()
	now := time.Date(2026, 10, 25, 14, 30, 0, 0, time.Local)

	lw := NewLogWriter(LogOptions{
		Dir:        dir,
		Mode:       config.LogAll,
		FlushEvery: 50 * time.Millisecond,
		Now:        func() time.Time { return now },
	})
	lw.Log(LogEntry{
		T:      now,
		Target: "example.com",
		IP:     "93.184.216.34",
		Source: "Ethernet",
		Status: StatusOK,
		RTT:    12.345,
	})
	lw.Log(LogEntry{
		T:             now.Add(time.Second),
		Target:        "1.1.1.1",
		IP:            "1.1.1.1",
		Source:        "Wi-Fi",
		Status:        StatusOK,
		RTT:           8.5,
		WifiSignal:    78,
		HasWifiSignal: true,
	})
	lw.Log(LogEntry{
		T:             now.Add(2 * time.Second),
		Target:        "1.1.1.1",
		IP:            "1.1.1.1",
		Source:        "Wi-Fi",
		Status:        StatusTimeout,
		WifiSignal:    0,
		HasWifiSignal: true,
	})
	lw.Close()

	fPath := filepath.Join(dir, "pingtracer-2026-10-25.csv")
	f, err := os.Open(fPath)
	if err != nil {
		t.Fatalf("Open failed: %v", err)
	}
	defer f.Close()

	r := csv.NewReader(f)
	records, err := r.ReadAll()
	if err != nil {
		t.Fatalf("ReadAll failed: %v", err)
	}
	if len(records) != 4 {
		t.Fatalf("expected 4 records, got %d", len(records))
	}
	// Header check
	if strings.Join(records[0], ",") != strings.Join(LogHeader, ",") {
		t.Errorf("header mismatch: %v vs %v", records[0], LogHeader)
	}
	if records[0][len(records[0])-1] != "wifi_signal_percent" {
		t.Errorf("expected last header column wifi_signal_percent, got %q", records[0][len(records[0])-1])
	}
	// Row check: no Wi-Fi signal -> empty trailing column
	row := records[1]
	if row[1] != "example.com" || row[2] != "93.184.216.34" || row[3] != "Ethernet" || row[4] != "ok" || row[5] != "12.35" || row[6] != "" {
		t.Errorf("unexpected row values without wifi: %v", row)
	}
	// Row check: connected Wi-Fi signal -> 78
	if records[2][6] != "78" {
		t.Errorf("expected wifi_signal_percent 78, got %q", records[2][6])
	}
	// Row check: connected Wi-Fi signal at 0% -> "0"
	if records[3][6] != "0" {
		t.Errorf("expected wifi_signal_percent 0, got %q", records[3][6])
	}
}

func TestLogWriterRetentionDaysAndSize(t *testing.T) {
	dir := t.TempDir()
	baseDate := time.Date(2026, 10, 25, 12, 0, 0, 0, time.Local)
	currNow := baseDate

	// Pre-create old files
	// Day -10, Day -5, Day -1, Today (Day 0)
	days := []int{-10, -5, -1, 0}
	for _, d := range days {
		dayTime := baseDate.AddDate(0, 0, d)
		name := fmt.Sprintf("pingtracer-%s.csv", dayTime.Format(logDateLayout))
		p := filepath.Join(dir, name)
		data := make([]byte, 1024) // 1KB per file
		if err := os.WriteFile(p, data, 0o644); err != nil {
			t.Fatalf("WriteFile failed: %v", err)
		}
	}

	// RetentionDays = 3 -> Day -10 and Day -5 should be deleted upon initialization
	lw := NewLogWriter(LogOptions{
		Dir:           dir,
		Mode:          config.LogAll,
		RetentionDays: 3,
		Now:           func() time.Time { return currNow },
	})
	lw.Close()

	entries, _ := os.ReadDir(dir)
	var remaining []string
	for _, e := range entries {
		remaining = append(remaining, e.Name())
	}
	// Expected remaining: Day -1, Day 0
	if len(remaining) != 2 {
		t.Fatalf("expected 2 files remaining after retention days, got %d: %v", len(remaining), remaining)
	}

	// Test MaxBytes cap
	// Set MaxBytes = 1500 bytes (Day -1 is 1024, Day 0 is 1024 -> total 2048 > 1500)
	// Day -1 should be pruned, today's file kept
	lw2 := NewLogWriter(LogOptions{
		Dir:           dir,
		Mode:          config.LogAll,
		RetentionDays: 30,
		MaxBytes:      1500,
		Now:           func() time.Time { return currNow },
	})
	lw2.Close()

	entries2, _ := os.ReadDir(dir)
	if len(entries2) != 1 || entries2[0].Name() != "pingtracer-2026-10-25.csv" {
		t.Fatalf("expected only today's file remaining after size cap, got: %v", entries2)
	}
}
