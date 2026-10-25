package pingmon

import (
	"math"
	"testing"
)

func TestRingWrapAndAt(t *testing.T) {
	r := NewRing(3)
	if r.Cap() != 3 {
		t.Fatalf("expected cap 3, got %d", r.Cap())
	}
	if r.Len() != 0 {
		t.Fatalf("expected len 0, got %d", r.Len())
	}

	// Push 1
	r.Push(Sample{T: 100, RTT: 10, Status: StatusOK})
	if r.Len() != 1 {
		t.Fatalf("expected len 1, got %d", r.Len())
	}
	if s := r.At(0); s.T != 100 || s.RTT != 10 {
		t.Fatalf("unexpected sample at 0: %+v", s)
	}

	// Push 2 and 3
	r.Push(Sample{T: 200, RTT: 20, Status: StatusOK})
	r.Push(Sample{T: 300, RTT: 30, Status: StatusOK})
	if r.Len() != 3 {
		t.Fatalf("expected len 3, got %d", r.Len())
	}
	if r.At(0).T != 100 || r.At(1).T != 200 || r.At(2).T != 300 {
		t.Fatalf("unexpected order before wrap: %v, %v, %v", r.At(0).T, r.At(1).T, r.At(2).T)
	}

	// Push 4 (wrap, evicts T=100)
	r.Push(Sample{T: 400, RTT: 40, Status: StatusOK})
	if r.Len() != 3 {
		t.Fatalf("expected len 3 after wrap, got %d", r.Len())
	}
	if r.At(0).T != 200 || r.At(1).T != 300 || r.At(2).T != 400 {
		t.Fatalf("unexpected order after 1 wrap: %v, %v, %v", r.At(0).T, r.At(1).T, r.At(2).T)
	}

	// Push 5 (wrap, evicts T=200)
	r.Push(Sample{T: 500, RTT: 50, Status: StatusOK})
	if r.At(0).T != 300 || r.At(1).T != 400 || r.At(2).T != 500 {
		t.Fatalf("unexpected order after 2 wraps: %v, %v, %v", r.At(0).T, r.At(1).T, r.At(2).T)
	}
}

func TestRingSince(t *testing.T) {
	r := NewRing(5)
	for i := 1; i <= 5; i++ {
		r.Push(Sample{T: int64(i * 100), RTT: float32(i * 10), Status: StatusOK})
	}

	// since before all
	ss := r.Since(50)
	if len(ss) != 5 {
		t.Fatalf("expected 5 samples, got %d", len(ss))
	}

	// since middle
	ss = r.Since(250)
	if len(ss) != 3 {
		t.Fatalf("expected 3 samples, got %d", len(ss))
	}
	if ss[0].T != 300 || ss[1].T != 400 || ss[2].T != 500 {
		t.Fatalf("unexpected since samples: %+v", ss)
	}

	// since exact match of sample 400
	ss = r.Since(400)
	if len(ss) != 1 || ss[0].T != 500 {
		t.Fatalf("expected 1 sample (500), got %+v", ss)
	}

	// since after all
	ss = r.Since(600)
	if len(ss) != 0 {
		t.Fatalf("expected 0 samples, got %d", len(ss))
	}
}

func TestRingStats(t *testing.T) {
	// Empty ring
	r := NewRing(10)
	st := r.StatsSince(0)
	if st.Sent != 0 || st.OK != 0 || st.Failed != 0 || st.LossPct != 0 || st.Avg != -1 || st.Last != -1 {
		t.Fatalf("unexpected stats on empty ring: %+v", st)
	}

	// Samples:
	// T=100: OK 10ms
	// T=200: OK 20ms (diff = 10ms)
	// T=300: Timeout
	// T=400: OK 30ms (diff from 20ms = 10ms)
	// T=500: OK 50ms (diff from 30ms = 20ms)
	r.Push(Sample{T: 100, RTT: 10, Status: StatusOK})
	r.Push(Sample{T: 200, RTT: 20, Status: StatusOK})
	r.Push(Sample{T: 300, Status: StatusTimeout})
	r.Push(Sample{T: 400, RTT: 30, Status: StatusOK})
	r.Push(Sample{T: 500, RTT: 50, Status: StatusOK})

	st = r.StatsSince(0)
	if st.Sent != 5 {
		t.Errorf("expected 5 sent, got %d", st.Sent)
	}
	if st.OK != 4 {
		t.Errorf("expected 4 ok, got %d", st.OK)
	}
	if st.Failed != 1 {
		t.Errorf("expected 1 failed, got %d", st.Failed)
	}
	if math.Abs(st.LossPct-20.0) > 0.001 {
		t.Errorf("expected 20%% loss, got %f", st.LossPct)
	}
	// avg: (10 + 20 + 30 + 50) / 4 = 110 / 4 = 27.5
	if math.Abs(st.Avg-27.5) > 0.001 {
		t.Errorf("expected avg 27.5, got %f", st.Avg)
	}
	if st.Min != 10 {
		t.Errorf("expected min 10, got %f", st.Min)
	}
	if st.Max != 50 {
		t.Errorf("expected max 50, got %f", st.Max)
	}
	if st.Last != 50 {
		t.Errorf("expected last 50, got %f", st.Last)
	}
	// Jitter: consecutive OK differences: |20-10| = 10, |30-20| = 10, |50-30| = 20. Mean: 40/3 ≈ 13.333
	expectedJitter := 40.0 / 3.0
	if math.Abs(st.Jitter-expectedJitter) > 0.001 {
		t.Errorf("expected jitter %f, got %f", expectedJitter, st.Jitter)
	}

	// Last sample failed
	r.Push(Sample{T: 600, Status: StatusTimeout})
	st = r.StatsSince(0)
	if st.Last != -1 {
		t.Errorf("expected last -1 when latest sample failed, got %f", st.Last)
	}

	// StatsSince with cutoff: from=400 (T=400, 500, 600)
	stPart := r.StatsSince(400)
	if stPart.Sent != 3 {
		t.Errorf("expected 3 sent for from=400, got %d", stPart.Sent)
	}
	if stPart.OK != 2 || stPart.Failed != 1 {
		t.Errorf("expected 2 OK, 1 failed, got OK=%d, fail=%d", stPart.OK, stPart.Failed)
	}
}
