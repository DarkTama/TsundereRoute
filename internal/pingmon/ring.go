// Package pingmon is a Ping Tracer style multi-host latency monitor.
//
// It is monitoring-only: nothing in this package influences failover.
// The design (one ping loop per host, per-host time series, loss/last/avg/max
// summary) is inspired by bp2008/pingtracer (MIT); see THIRD_PARTY_NOTICES.md.
package pingmon

import "math"

// SampleStatus classifies one ping sample. The numeric values are part of the
// compact wire format used by /api/pingmon/history and the SSE stream.
type SampleStatus uint8

const (
	StatusOK      SampleStatus = 0
	StatusTimeout SampleStatus = 1
	StatusBlocked SampleStatus = 2
	StatusError   SampleStatus = 3
)

func (s SampleStatus) String() string {
	switch s {
	case StatusOK:
		return "ok"
	case StatusTimeout:
		return "timeout"
	case StatusBlocked:
		return "blocked"
	default:
		return "error"
	}
}

// Local (non-OS) error codes carried in Sample.Code.
const (
	CodeResolveFailed  = 2
	CodeSourceNotFound = 3
	CodeGatewayUnknown = 4
)

// Sample is one ping result. T is the send time in unix milliseconds.
type Sample struct {
	T          int64
	RTT        float32 // milliseconds; meaningful only when Status == StatusOK
	Status     SampleStatus
	Code       uint32
	WifiSignal uint8 // 0-100 when HasWifi is true
	HasWifi    bool
	VPN        string
}

// Ring is a fixed-capacity, time-ordered sample buffer that overwrites the
// oldest entry when full. It is not goroutine-safe; callers lock.
type Ring struct {
	buf  []Sample
	head int // index of the next write
	n    int
}

// NewRing creates a ring holding up to capacity samples (minimum 1).
func NewRing(capacity int) *Ring {
	if capacity < 1 {
		capacity = 1
	}
	return &Ring{buf: make([]Sample, capacity)}
}

// Cap returns the capacity.
func (r *Ring) Cap() int { return len(r.buf) }

// Len returns the number of stored samples.
func (r *Ring) Len() int { return r.n }

// Push appends a sample, evicting the oldest if full.
func (r *Ring) Push(s Sample) {
	r.buf[r.head] = s
	r.head = (r.head + 1) % len(r.buf)
	if r.n < len(r.buf) {
		r.n++
	}
}

// At returns the i-th sample, 0 being the oldest.
func (r *Ring) At(i int) Sample {
	start := (r.head - r.n + len(r.buf)) % len(r.buf)
	return r.buf[(start+i)%len(r.buf)]
}

// Since returns, oldest first, all samples with T > since.
func (r *Ring) Since(since int64) []Sample {
	k := 0
	for i := r.n - 1; i >= 0; i-- {
		if r.At(i).T <= since {
			break
		}
		k++
	}
	out := make([]Sample, k)
	for j := 0; j < k; j++ {
		out[j] = r.At(r.n - k + j)
	}
	return out
}

// Stats are rolling statistics. RTT figures are -1 when no successful ping
// exists in the window.
type Stats struct {
	Sent    int     `json:"sent"`
	OK      int     `json:"ok"`
	Failed  int     `json:"failed"`
	LossPct float64 `json:"loss_pct"`
	Last    float64 `json:"last_ms"`
	Avg     float64 `json:"avg_ms"`
	Min     float64 `json:"min_ms"`
	Max     float64 `json:"max_ms"`
	Jitter  float64 `json:"jitter_ms"`
}

// StatsSince computes stats over samples with T >= from.
// Last is the newest sample's RTT, or -1 if that sample failed.
// Jitter is the mean absolute difference of consecutive successful RTTs.
func (r *Ring) StatsSince(from int64) Stats {
	st := Stats{Last: -1, Avg: -1, Min: -1, Max: -1, Jitter: -1}
	var sum, jsum float64
	var jn int
	var prev float64
	havePrev := false
	// find first index inside window
	first := r.n
	for i := r.n - 1; i >= 0; i-- {
		if r.At(i).T < from {
			break
		}
		first = i
	}
	for i := first; i < r.n; i++ {
		s := r.At(i)
		st.Sent++
		if s.Status != StatusOK {
			st.Failed++
			if i == r.n-1 {
				st.Last = -1
			}
			continue
		}
		st.OK++
		v := float64(s.RTT)
		sum += v
		if st.Min < 0 || v < st.Min {
			st.Min = v
		}
		if v > st.Max {
			st.Max = v
		}
		if havePrev {
			jsum += math.Abs(v - prev)
			jn++
		}
		prev, havePrev = v, true
		if i == r.n-1 {
			st.Last = v
		}
	}
	if st.Sent > 0 {
		st.LossPct = float64(st.Failed) * 100 / float64(st.Sent)
	}
	if st.OK > 0 {
		st.Avg = sum / float64(st.OK)
	}
	if jn > 0 {
		st.Jitter = jsum / float64(jn)
	}
	return st
}
