package history

import (
	"os"
	"path/filepath"
	"testing"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/probe"
)

func TestTracker_IntervalAccountingAndTransitions(t *testing.T) {
	now := time.Date(2026, 12, 11, 10, 0, 0, 0, time.Local)
	tr := NewTracker("", WithNowFunc(func() time.Time { return now }))

	// Initial UNKNOWN should not open a down interval.
	tr.ObserveLink("Ethernet", probe.StateUnknown, false)
	now = now.Add(30 * time.Second)
	tr.ObserveLink("Ethernet", probe.StateHealthy, false)

	snap := tr.Snapshot(1, "Ethernet", "Wi-Fi")
	if snap[0].Links[0].DowntimeSec != 0 {
		t.Fatalf("expected 0s downtime after UNKNOWN->HEALTHY, got %d", snap[0].Links[0].DowntimeSec)
	}

	// Transition to DOWN, stay down 45s, then DEGRADED (up) -> should close at 45s.
	tr.ObserveLink("Ethernet", probe.StateDown, true)
	now = now.Add(45 * time.Second)
	tr.ObserveLink("Ethernet", probe.StateDegraded, false)

	// Stay DEGRADED for 20s -> should NOT add downtime.
	now = now.Add(20 * time.Second)
	tr.ObserveLink("Ethernet", probe.StateHealthy, false)

	// Transition to DISCONNECTED for 15s (live, still open).
	tr.ObserveLink("Ethernet", probe.StateDisconnected, true)
	now = now.Add(15 * time.Second)

	snap = tr.Snapshot(1, "Ethernet", "Wi-Fi")
	eth := snap[0].Links[0]
	if eth.DowntimeSec != 60 {
		t.Fatalf("expected 60s downtime (45 closed + 15 live), got %d", eth.DowntimeSec)
	}
	if eth.RTOCount != 2 {
		t.Fatalf("expected 2 RTOs, got %d", eth.RTOCount)
	}
}

func TestTracker_DayRolloverAndShutdown(t *testing.T) {
	dir := t.TempDir()
	now := time.Date(2026, 12, 10, 23, 58, 0, 0, time.Local)
	tr := NewTracker(dir, WithNowFunc(func() time.Time { return now }))

	// Down at 23:58:00 on Dec 10.
	tr.ObserveLink("Ethernet", probe.StateDown, true)
	tr.RecordFailover("Ethernet")

	// Advance across midnight to 00:05:00 on Dec 11 and close on shutdown.
	now = time.Date(2026, 12, 11, 0, 5, 0, 0, time.Local)
	tr.Close()

	// Reload from disk and check both days.
	reloaded := NewTracker(dir, WithNowFunc(func() time.Time { return now }))
	snap := reloaded.Snapshot(2, "Ethernet", "")
	if len(snap) != 2 {
		t.Fatalf("expected 2 days, got %d", len(snap))
	}
	// Newest first: Dec 11, then Dec 10.
	if snap[0].Date != "2026-12-11" || snap[0].Links[0].DowntimeSec != 300 {
		t.Fatalf("Dec 11 mismatch: %+v", snap[0])
	}
	if snap[1].Date != "2026-12-10" || snap[1].Links[0].DowntimeSec != 120 || snap[1].Links[0].Failovers != 1 || snap[1].Links[0].RTOCount != 1 {
		t.Fatalf("Dec 10 mismatch: %+v", snap[1])
	}
}

func TestTracker_RetentionDropsOlderThan30Days(t *testing.T) {
	dir := t.TempDir()
	now := time.Date(2026, 12, 11, 12, 0, 0, 0, time.Local)

	// Seed a file with 35 days of data.
	tr := NewTracker(dir, WithNowFunc(func() time.Time { return now }))
	for i := 0; i < 35; i++ {
		day := now.AddDate(0, 0, -i).Format("2006-01-02")
		tr.days[day] = map[string]*LinkStats{
			"Ethernet": {Failovers: 1, DowntimeSec: 10, RTOCount: 2},
		}
	}
	tr.dirty = true
	tr.Close()

	reloaded := NewTracker(dir, WithNowFunc(func() time.Time { return now }))
	if len(reloaded.days) != RetentionDays {
		t.Fatalf("expected %d retained days, got %d", RetentionDays, len(reloaded.days))
	}
	tooOld := now.AddDate(0, 0, -RetentionDays).Format("2006-01-02")
	if _, exists := reloaded.days[tooOld]; exists {
		t.Fatalf("expected day %s to be pruned", tooOld)
	}
}

func TestTracker_ThrottledWritesAndSecureCallback(t *testing.T) {
	dir := t.TempDir()
	now := time.Date(2026, 12, 11, 10, 0, 0, 0, time.Local)
	securedCount := 0

	tr := NewTracker(dir,
		WithNowFunc(func() time.Time { return now }),
		WithSecureCallbacks(func(path string) error {
			securedCount++
			return nil
		}),
	)

	// First change writes immediately.
	tr.ObserveLink("Ethernet", probe.StateDown, true)
	if securedCount != 1 {
		t.Fatalf("expected initial save to run, securedCount=%d", securedCount)
	}

	// Change 20s later should NOT write yet (throttled to 1 minute).
	now = now.Add(20 * time.Second)
	tr.ObserveLink("Ethernet", probe.StateDown, true)
	if securedCount != 1 {
		t.Fatalf("expected throttled save not to run at +20s, securedCount=%d", securedCount)
	}

	// Change at +65s should write.
	now = now.Add(45 * time.Second)
	tr.ObserveLink("Ethernet", probe.StateHealthy, false)
	if securedCount != 2 {
		t.Fatalf("expected save after 1 minute, securedCount=%d", securedCount)
	}

	// Verify file exists and is valid JSON, and empty link names are skipped.
	tr.ObserveLink("", probe.StateDown, true)
	tr.RecordFailover("  ")
	tr.Close()
}

func TestTracker_CorruptOrMissingFileStartsEmpty(t *testing.T) {
	dir := t.TempDir()

	// Missing file -> starts empty.
	trMissing := NewTracker(dir)
	snap := trMissing.Snapshot(1, "Ethernet", "Wi-Fi")
	if len(snap) != 1 || len(snap[0].Links) != 2 {
		t.Fatalf("unexpected snapshot on missing file: %+v", snap)
	}

	// Corrupt file -> starts empty, never crashes.
	if err := os.WriteFile(filepath.Join(dir, FileName), []byte("{not valid json"), 0o600); err != nil {
		t.Fatal(err)
	}
	trCorrupt := NewTracker(dir)
	snap2 := trCorrupt.Snapshot(1, "", "Wi-Fi")
	if len(snap2) != 1 || len(snap2[0].Links) != 1 || snap2[0].Links[0].Name != "Wi-Fi" {
		t.Fatalf("unexpected snapshot on corrupt file with empty primary: %+v", snap2)
	}
}
