package routing

import (
	"encoding/json"
	"os"
	"path/filepath"
	"testing"
	"time"
)

func TestResolveAdapterName(t *testing.T) {
	name, err := ResolveAdapterName("Ethernet")
	if err != nil {
		t.Logf("ResolveAdapterName notice: %v", err)
	}
	if name == "" {
		t.Error("expected non-empty resolved name")
	}
}

func TestMetricBackupPersistenceAndRestore(t *testing.T) {
	tmpDir, err := os.MkdirTemp("", "tsundere-metric-test")
	if err != nil {
		t.Fatalf("failed to create temp dir: %v", err)
	}
	defer os.RemoveAll(tmpDir)

	backupPath := filepath.Join(tmpDir, "metric-backup.json")

	mgr := &MetricManager{
		primaryName:     "Ethernet",
		secondaryName:   "Wi-Fi",
		backupFilePath:  backupPath,
		restoreOverride: func(*SavedMetric) error { return nil },
		primarySaved: &SavedMetric{
			AdapterName:        "Ethernet",
			IfIndex:            10,
			OriginalMetric:     25,
			UseAutomaticMetric: true,
		},
		secondarySaved: &SavedMetric{
			AdapterName:        "Wi-Fi",
			IfIndex:            20,
			OriginalMetric:     55,
			UseAutomaticMetric: false,
		},
	}

	// Persist to backup file
	mgr.persistBackupLocked()

	// Verify file was written
	data, err := os.ReadFile(backupPath)
	if err != nil {
		t.Fatalf("failed to read persisted backup file: %v", err)
	}

	var bf MetricBackupFile
	if err := json.Unmarshal(data, &bf); err != nil {
		t.Fatalf("failed to parse backup file JSON: %v", err)
	}

	if bf.Primary == nil || bf.Primary.AdapterName != "Ethernet" || !bf.Primary.UseAutomaticMetric {
		t.Errorf("primary backup mismatch: %+v", bf.Primary)
	}
	if bf.Secondary == nil || bf.Secondary.AdapterName != "Wi-Fi" || bf.Secondary.UseAutomaticMetric {
		t.Errorf("secondary backup mismatch: %+v", bf.Secondary)
	}

	// Verify Restore removes the backup file
	mgr.Restore()
	if _, err := os.Stat(backupPath); !os.IsNotExist(err) {
		t.Errorf("expected backup file to be removed after Restore(), but it still exists")
	}

	// Test stale backup restoration
	staleFile := filepath.Join(tmpDir, "stale-backup.json")
	staleContent, _ := json.Marshal(MetricBackupFile{
		Timestamp: time.Now().Add(-1 * time.Hour),
		Primary: &SavedMetric{
			AdapterName:        "Ethernet",
			IfIndex:            10,
			OriginalMetric:     10,
			UseAutomaticMetric: true,
		},
	})
	_ = os.WriteFile(staleFile, staleContent, 0600)

	mgrStale := &MetricManager{
		backupFilePath:  staleFile,
		restoreOverride: func(*SavedMetric) error { return nil },
	}
	mgrStale.RestoreStaleBackup()

	if _, err := os.Stat(staleFile); !os.IsNotExist(err) {
		t.Errorf("expected stale backup file to be removed after RestoreStaleBackup(), but it still exists")
	}
}
