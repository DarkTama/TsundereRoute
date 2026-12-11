package trace

// VerdictKind classifies the diagnostic conclusion of an MTR trace.
type VerdictKind string

const (
	// VerdictCollecting is returned before MinVerdictRounds rounds have completed.
	VerdictCollecting VerdictKind = "collecting"
	// VerdictHealthy indicates packets reach the destination without persistent loss.
	VerdictHealthy VerdictKind = "healthy"
	// VerdictLocalNetwork indicates persistent loss starting at hop 1 (gateway / local Wi-Fi or cable).
	VerdictLocalNetwork VerdictKind = "local_network"
	// VerdictIspOrBeyond indicates persistent loss starting at hop N > 1.
	VerdictIspOrBeyond VerdictKind = "isp_or_beyond"
	// VerdictDestinationUnanswered indicates the final hop never answered ICMP probes.
	VerdictDestinationUnanswered VerdictKind = "destination_unanswered"
)

// MinVerdictRounds is the minimum number of completed rounds before a diagnostic
// verdict is produced (before this, VerdictCollecting is returned).
const MinVerdictRounds = 20

const (
	// minPersistentLossCount and minPersistentLossPct ensure a single stray dropped
	// packet does not trigger a loss verdict on noise.
	minPersistentLossCount = 2
	minPersistentLossPct   = 2.0
)

func isLossy(h HopStats) bool {
	lost := h.Sent - h.Received
	return lost >= minPersistentLossCount && h.LossPct >= minPersistentLossPct
}

// HopStats holds cumulative MTR statistics for one TTL hop.
type HopStats struct {
	Hop      int     `json:"hop"`
	Address  string  `json:"address"`
	Hostname string  `json:"hostname,omitempty"`
	Sent     int     `json:"sent"`
	Received int     `json:"received"`
	LossPct  float64 `json:"loss_pct"`
	LastMs   float64 `json:"last_ms"`
	AvgMs    float64 `json:"avg_ms"`
	BestMs   float64 `json:"best_ms"`
	WorstMs  float64 `json:"worst_ms"`
	JitterMs float64 `json:"jitter_ms"`
}

// Verdict is the diagnostic summary computed from hop statistics.
type Verdict struct {
	Kind VerdictKind `json:"kind"`
	Hop  int         `json:"hop,omitempty"`
}

// ComputeVerdict evaluates hop statistics and returns a localized-ready verdict.
//
// Rules:
//   - Before MinVerdictRounds (20) rounds, returns VerdictCollecting.
//   - If the final hop has zero replies, returns VerdictDestinationUnanswered.
//   - A hop counts as lossy only when it lost at least 2 packets AND >= 2% loss.
//   - Loss on intermediate hops that does not continue to the final hop is ignored
//     (ICMP rate limiting on transit routers).
//   - Persistent loss continuing to the final hop starting at hop 1 returns
//     VerdictLocalNetwork; starting at hop N > 1 returns VerdictIspOrBeyond with Hop=N.
//   - Silent ("*") intermediate hops (Received == 0) do not count as loss origin
//     unless an earlier answering hop before them also had persistent loss.
func ComputeVerdict(hops []HopStats, rounds int) Verdict {
	if rounds < MinVerdictRounds || len(hops) == 0 {
		return Verdict{Kind: VerdictCollecting}
	}

	lastIdx := len(hops) - 1
	final := hops[lastIdx]
	if final.Received == 0 {
		return Verdict{Kind: VerdictDestinationUnanswered}
	}
	if !isLossy(final) {
		return Verdict{Kind: VerdictHealthy}
	}

	// Walk backwards from the destination hop to find where persistent loss begins.
	startIdx := lastIdx
	for i := lastIdx - 1; i >= 0; i-- {
		h := hops[i]
		if h.Received == 0 {
			// A router that ignores TTL-exceeded completely ("*") does not mean
			// loss started there, unless an earlier answering hop also has loss.
			if hasEarlierLoss(hops[:i]) {
				continue
			}
			break
		}
		if !isLossy(h) {
			break
		}
		startIdx = i
	}

	startHop := hops[startIdx].Hop
	if startHop <= 1 {
		return Verdict{Kind: VerdictLocalNetwork, Hop: 1}
	}
	return Verdict{Kind: VerdictIspOrBeyond, Hop: startHop}
}

func hasEarlierLoss(prefix []HopStats) bool {
	for i := len(prefix) - 1; i >= 0; i-- {
		if prefix[i].Received == 0 {
			continue
		}
		return isLossy(prefix[i])
	}
	return false
}
