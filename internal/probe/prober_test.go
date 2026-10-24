package probe

import (
	"testing"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
)

func TestStatsRecomputeMetrics(t *testing.T) {
	cfg := config.DefaultConfig()
	cfg.FailoverThreshold = 3
	cfg.RecoveryThreshold = 2

	stat := &InterfaceStats{
		ConfiguredName: "Ethernet",
		State:          StateUnknown,
		History:        make([]Sample, 0, 10),
	}

	// Record 3 successful samples with 10ms, 20ms, 30ms latency
	now := time.Now()
	stat.recordSample(Sample{Timestamp: now, LatencyMs: 10, Success: true}, 10)
	stat.recordSample(Sample{Timestamp: now, LatencyMs: 20, Success: true}, 10)
	stat.recordSample(Sample{Timestamp: now, LatencyMs: 30, Success: true}, 10)
	stat.ConsecutiveSuccesses = 3
	stat.ConsecutiveFailures = 0

	stat.recomputeMetrics(cfg)

	if stat.PacketLoss != 0.0 {
		t.Errorf("expected 0%% loss, got %f", stat.PacketLoss)
	}
	if stat.AvgLatencyMs != 20.0 {
		t.Errorf("expected avg latency 20ms, got %f", stat.AvgLatencyMs)
	}
	if stat.MinLatencyMs != 10.0 {
		t.Errorf("expected min latency 10ms, got %f", stat.MinLatencyMs)
	}
	if stat.MaxLatencyMs != 30.0 {
		t.Errorf("expected max latency 30ms, got %f", stat.MaxLatencyMs)
	}
	if stat.State != StateHealthy {
		t.Errorf("expected state Healthy, got %s", stat.State)
	}

	// Now record failures exceeding failover threshold
	stat.recordSample(Sample{Timestamp: now, LatencyMs: 0, Success: false}, 10)
	stat.recordSample(Sample{Timestamp: now, LatencyMs: 0, Success: false}, 10)
	stat.recordSample(Sample{Timestamp: now, LatencyMs: 0, Success: false}, 10)
	stat.ConsecutiveFailures = 3
	stat.ConsecutiveSuccesses = 0

	stat.recomputeMetrics(cfg)

	if stat.State != StateDown {
		t.Errorf("expected state Down after 3 failures, got %s", stat.State)
	}
	if stat.PacketLoss != 50.0 {
		t.Errorf("expected 50%% loss (3/6), got %f", stat.PacketLoss)
	}
}
