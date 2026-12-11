package trace

import (
	"context"
	"errors"
	"math"
	"net"
	"sync"
	"sync/atomic"
	"testing"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/icmp"
	"github.com/DarkTama/TsundereRoute/internal/routing"
)

func TestComputeVerdict(t *testing.T) {
	hopN := func(n, sent, recv int) HopStats {
		addr := "10.0.0.1"
		if recv == 0 {
			addr = "*"
		}
		return HopStats{
			Hop:      n,
			Address:  addr,
			Sent:     sent,
			Received: recv,
			LossPct:  float64(sent-recv) * 100.0 / float64(sent),
		}
	}
	hop := func(n int, recv int, loss float64) HopStats {
		addr := "10.0.0.1"
		if recv == 0 {
			addr = "*"
		}
		return HopStats{
			Hop:      n,
			Address:  addr,
			Sent:     20,
			Received: recv,
			LossPct:  loss,
		}
	}

	tests := []struct {
		name   string
		rounds int
		hops   []HopStats
		want   Verdict
	}{
		{
			name:   "collecting before 20 rounds",
			rounds: 19,
			hops:   []HopStats{hop(1, 10, 50), hop(2, 10, 50)},
			want:   Verdict{Kind: VerdictCollecting},
		},
		{
			name:   "collecting when no hops",
			rounds: 25,
			hops:   nil,
			want:   Verdict{Kind: VerdictCollecting},
		},
		{
			name:   "healthy path with zero loss",
			rounds: 20,
			hops:   []HopStats{hop(1, 20, 0), hop(2, 20, 0), hop(3, 20, 0)},
			want:   Verdict{Kind: VerdictHealthy},
		},
		{
			name:   "intermediate hop loss ignored when destination is healthy (ICMP rate limiting)",
			rounds: 25,
			hops:   []HopStats{hop(1, 25, 0), hop(2, 10, 60), hop(3, 25, 0)},
			want:   Verdict{Kind: VerdictHealthy},
		},
		{
			name:   "hop 1 rate limiting ignored when hop 2 and dest are healthy",
			rounds: 20,
			hops:   []HopStats{hop(1, 12, 40), hop(2, 20, 0), hop(3, 20, 0)},
			want:   Verdict{Kind: VerdictHealthy},
		},
		{
			name:   "persistent loss starting at hop 1 is local network",
			rounds: 20,
			hops:   []HopStats{hop(1, 16, 20), hop(2, 16, 20), hop(3, 16, 20)},
			want:   Verdict{Kind: VerdictLocalNetwork, Hop: 1},
		},
		{
			name:   "persistent loss starting at hop 3 is ISP or beyond",
			rounds: 20,
			hops:   []HopStats{hop(1, 20, 0), hop(2, 20, 0), hop(3, 15, 25), hop(4, 15, 25)},
			want:   Verdict{Kind: VerdictIspOrBeyond, Hop: 3},
		},
		{
			name:   "loss only at final hop attributes to final hop",
			rounds: 20,
			hops:   []HopStats{hop(1, 20, 0), hop(2, 20, 0), hop(3, 14, 30)},
			want:   Verdict{Kind: VerdictIspOrBeyond, Hop: 3},
		},
		{
			name:   "intermediate rate limiting before clean hop does not shift later ISP loss start",
			rounds: 20,
			hops:   []HopStats{hop(1, 20, 0), hop(2, 10, 50), hop(3, 20, 0), hop(4, 15, 25), hop(5, 15, 25)},
			want:   Verdict{Kind: VerdictIspOrBeyond, Hop: 4},
		},
		{
			name:   "silent star hop before ISP loss does not claim star hop as origin",
			rounds: 20,
			hops:   []HopStats{hop(1, 20, 0), hop(2, 0, 100), hop(3, 15, 25), hop(4, 15, 25)},
			want:   Verdict{Kind: VerdictIspOrBeyond, Hop: 3},
		},
		{
			name:   "silent star hop between two lossy hops preserves earlier start at hop 1",
			rounds: 20,
			hops:   []HopStats{hop(1, 15, 25), hop(2, 0, 100), hop(3, 15, 25), hop(4, 15, 25)},
			want:   Verdict{Kind: VerdictLocalNetwork, Hop: 1},
		},
		{
			name:   "destination never answers",
			rounds: 20,
			hops:   []HopStats{hop(1, 20, 0), hop(2, 20, 0), hop(3, 0, 100), hop(4, 0, 100)},
			want:   Verdict{Kind: VerdictDestinationUnanswered},
		},
		{
			name:   "one stray loss at the destination is healthy",
			rounds: 20,
			hops:   []HopStats{hopN(1, 20, 20), hopN(2, 20, 20), hopN(3, 20, 19)},
			want:   Verdict{Kind: VerdictHealthy},
		},
		{
			name:   "one stray loss at hop 1 and destination is healthy",
			rounds: 20,
			hops:   []HopStats{hopN(1, 20, 19), hopN(2, 20, 20), hopN(3, 20, 19)},
			want:   Verdict{Kind: VerdictHealthy},
		},
		{
			name:   "one stray loss at hop 1 ignored when destination has real loss",
			rounds: 20,
			hops:   []HopStats{hopN(1, 20, 19), hopN(2, 20, 20), hopN(3, 20, 18)},
			want:   Verdict{Kind: VerdictIspOrBeyond, Hop: 3},
		},
		{
			name:   "two losses below 2 percent over 200 rounds is healthy",
			rounds: 200,
			hops:   []HopStats{hopN(1, 200, 198), hopN(2, 200, 198)},
			want:   Verdict{Kind: VerdictHealthy},
		},
		{
			name:   "two or more losses continuing from hop 1 is local network",
			rounds: 20,
			hops:   []HopStats{hopN(1, 20, 18), hopN(2, 20, 18), hopN(3, 20, 18)},
			want:   Verdict{Kind: VerdictLocalNetwork, Hop: 1},
		},
		{
			name:   "loss beginning at hop 4 continuing to destination is isp_or_beyond hop 4",
			rounds: 20,
			hops:   []HopStats{hopN(1, 20, 20), hopN(2, 20, 20), hopN(3, 20, 20), hopN(4, 20, 17), hopN(5, 20, 17)},
			want:   Verdict{Kind: VerdictIspOrBeyond, Hop: 4},
		},
		{
			name:   "heavy loss only at an intermediate hop is healthy",
			rounds: 25,
			hops:   []HopStats{hopN(1, 25, 25), hopN(2, 25, 5), hopN(3, 25, 25)},
			want:   Verdict{Kind: VerdictHealthy},
		},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			got := ComputeVerdict(tc.hops, tc.rounds)
			if got != tc.want {
				t.Fatalf("ComputeVerdict() = %+v, want %+v", got, tc.want)
			}
		})
	}
}

func TestValidateTargetAndMaxHops(t *testing.T) {
	validTargets := []string{"1.1.1.1", "8.8.8.8", "localhost", "sg.valve.net", "my-game-01.example.com."}
	for _, target := range validTargets {
		if err := ValidateTarget(target); err != nil {
			t.Errorf("ValidateTarget(%q) unexpected error: %v", target, err)
		}
	}

	invalidTargets := []string{"", "   ", "2001:4860:4860::8888", "bad target", "http://1.1.1.1", "1.1.1.1:80", "999.999.999.999", "-bad.com", "bad-.com"}
	for _, target := range invalidTargets {
		if err := ValidateTarget(target); err == nil {
			t.Errorf("ValidateTarget(%q) expected error, got nil", target)
		}
	}

	if got, err := ValidateMaxHops(0); err != nil || got != DefaultMaxHops {
		t.Fatalf("ValidateMaxHops(0) = (%d, %v), want (%d, nil)", got, err, DefaultMaxHops)
	}
	if got, err := ValidateMaxHops(64); err != nil || got != 64 {
		t.Fatalf("ValidateMaxHops(64) = (%d, %v), want (64, nil)", got, err)
	}
	for _, bad := range []int{-1, 65, 100} {
		if _, err := ValidateMaxHops(bad); err == nil {
			t.Errorf("ValidateMaxHops(%d) expected error, got nil", bad)
		}
	}
}

func testAdapters() ([]routing.AdapterDetail, error) {
	return []routing.AdapterDetail{
		{
			Name:       "Ethernet",
			OperStatus: 1,
			IfType:     6,
			IPv4:       net.ParseIP("192.168.1.10").To4(),
			IPv4s:      []net.IP{net.ParseIP("192.168.1.10").To4()},
		},
		{
			Name:       "Wi-Fi",
			OperStatus: 1,
			IfType:     71,
			IPv4:       net.ParseIP("192.168.2.20").To4(),
			IPv4s:      []net.IP{net.ParseIP("192.168.2.20").To4()},
		},
		{
			Name:              "vEthernet (Default Switch)",
			OperStatus:        1,
			IfType:            6,
			IsVirtualOrTunnel: true,
			IPv4:              net.ParseIP("172.18.0.1").To4(),
			IPv4s:             []net.IP{net.ParseIP("172.18.0.1").To4()},
		},
	}, nil
}

func TestMTRLoopDiscoveryLossStatsAndReverseDNS(t *testing.T) {
	var ttlCalls [11]atomic.Int32
	var rdnsCalls atomic.Int32

	// Path:
	// TTL 1 -> 192.168.1.1 (0% loss, RTTs 10, 20, ...)
	// TTL 2 -> "*" (timeout)
	// TTL 3 -> 1.1.1.1 (destination; hops beyond 3 must not appear in snapshot,
	//                   and once destTTL=3 is known only TTL 1..5 are probed)
	pinger := icmp.PingerFunc(func(src, dst net.IP, ttl int, timeout time.Duration) icmp.Result {
		if ttl < len(ttlCalls) {
			ttlCalls[ttl].Add(1)
		}
		switch ttl {
		case 1:
			n := ttlCalls[1].Load()
			rtt := 10.0
			if n%2 == 0 {
				rtt = 20.0
			}
			return icmp.Result{Status: icmp.StatusTTLExpired, Addr: net.ParseIP("192.168.1.1").To4(), RTT: rtt}
		case 2:
			return icmp.Result{Status: icmp.StatusTimeout}
		case 3:
			n := ttlCalls[3].Load()
			// Drop 1 out of 4 packets at destination to verify loss stats and no spillover to TTL 4.
			if n%4 == 0 {
				return icmp.Result{Status: icmp.StatusTimeout}
			}
			return icmp.Result{Status: icmp.StatusOK, Addr: dst, RTT: 30.0}
		default:
			return icmp.Result{Status: icmp.StatusOK, Addr: dst, RTT: 30.0}
		}
	})

	mgr := New(Deps{
		Pinger: pinger,
		ReverseLookup: func(ctx context.Context, ip string) (string, error) {
			rdnsCalls.Add(1)
			if ip == "1.1.1.1" {
				return "one.one.one.one.", nil
			}
			return "", errors.New("no ptr")
		},
		Adapters: testAdapters,
	}, WithRoundInterval(2*time.Millisecond), WithProbeTimeout(2*time.Millisecond))
	defer mgr.Close()

	_, err := mgr.Start(context.Background(), StartRequest{
		Target:   "1.1.1.1",
		Adapters: []string{"Ethernet"},
		MaxHops:  10,
	})
	if err != nil {
		t.Fatalf("Start failed: %v", err)
	}

	// Wait until at least 20 rounds complete and rDNS settles.
	deadline := time.Now().Add(3 * time.Second)
	var st Status
	for time.Now().Before(deadline) {
		st = mgr.Status()
		if len(st.Sessions) == 1 && st.Sessions[0].Rounds >= 20 &&
			len(st.Sessions[0].Hops) == 3 && st.Sessions[0].Hops[2].Hostname != "" {
			break
		}
		time.Sleep(5 * time.Millisecond)
	}
	st = mgr.Stop()

	// Once destTTL=3 was learned on round 1, TTLs > knownDestTTL+2 (6..10) must not be probed again.
	for ttl := 6; ttl <= 10; ttl++ {
		if got := ttlCalls[ttl].Load(); got > 1 {
			t.Fatalf("expected TTL %d to be probed at most once (round 1), got %d calls", ttl, got)
		}
	}
	if len(st.Sessions) != 1 {
		t.Fatalf("expected 1 session, got %d", len(st.Sessions))
	}
	sess := st.Sessions[0]
	if sess.Rounds < 20 || !sess.Reached {
		t.Fatalf("expected >=20 rounds and Reached=true, got rounds=%d reached=%v", sess.Rounds, sess.Reached)
	}
	if len(sess.Hops) != 3 {
		t.Fatalf("expected 3 hops, got %d: %+v", len(sess.Hops), sess.Hops)
	}

	h1 := sess.Hops[0]
	if h1.Address != "192.168.1.1" || h1.Hostname != "" || h1.LossPct != 0 || h1.BestMs != 10 || h1.WorstMs != 20 {
		t.Fatalf("unexpected hop 1: %+v", h1)
	}
	if math.Abs(h1.AvgMs-15.0) > 1.0 || h1.JitterMs <= 0 {
		t.Fatalf("expected avg~15 and stddev jitter>0 on hop 1, got avg=%v jitter=%v", h1.AvgMs, h1.JitterMs)
	}

	h2 := sess.Hops[1]
	if h2.Address != "*" || h2.Received != 0 || h2.LossPct != 100 || h2.AvgMs != -1 {
		t.Fatalf("unexpected silent hop 2: %+v", h2)
	}

	h3 := sess.Hops[2]
	if h3.Address != "1.1.1.1" || h3.LossPct <= 0 || h3.Sent != sess.Rounds {
		t.Fatalf("unexpected dest hop 3: %+v", h3)
	}
	if h3.Hostname != "one.one.one.one" {
		t.Fatalf("expected cached hostname one.one.one.one, got %q", h3.Hostname)
	}
	// Reverse DNS should be cached (only once per unique IP: 192.168.1.1 and 1.1.1.1 -> 2 calls).
	if got := rdnsCalls.Load(); got != 2 {
		t.Fatalf("expected 2 cached reverse DNS lookups, got %d", got)
	}
	if sess.Verdict.Kind != VerdictIspOrBeyond || sess.Verdict.Hop != 3 {
		t.Fatalf("expected VerdictIspOrBeyond at hop 3, got %+v", sess.Verdict)
	}
}

func TestParallelAdapterSessionsAndReplaceAndIdleStop(t *testing.T) {
	var mu sync.Mutex
	seenSrcs := map[string]int{}

	pinger := icmp.PingerFunc(func(src, dst net.IP, ttl int, timeout time.Duration) icmp.Result {
		mu.Lock()
		seenSrcs[src.String()]++
		mu.Unlock()
		return icmp.Result{Status: icmp.StatusOK, Addr: dst, RTT: 5.0}
	})

	mgr := New(Deps{
		Pinger: pinger,
		LookupIPv4: func(ctx context.Context, host string) ([]net.IP, error) {
			return []net.IP{net.ParseIP("8.8.8.8").To4()}, nil
		},
		Adapters: testAdapters,
	}, WithRoundInterval(5*time.Millisecond), WithProbeTimeout(5*time.Millisecond), WithIdleTimeout(40*time.Millisecond))
	defer mgr.Close()

	// Empty adapters defaults to all connected non-virtual adapters (Ethernet + Wi-Fi).
	st, err := mgr.Start(context.Background(), StartRequest{Target: "dns.google"})
	if err != nil {
		t.Fatalf("Start failed: %v", err)
	}
	if st.MaxHops != DefaultMaxHops || st.TargetIP != "8.8.8.8" || len(st.Sessions) != 2 {
		t.Fatalf("unexpected initial status: %+v", st)
	}

	// Wait for auto-stop when no stream subscriber is connected.
	deadline := time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) {
		if !mgr.Status().Running {
			break
		}
		time.Sleep(5 * time.Millisecond)
	}
	if mgr.Status().Running {
		t.Fatalf("expected trace to auto-stop after idle timeout with no subscribers")
	}

	mu.Lock()
	ethCount := seenSrcs["192.168.1.10"]
	wifiCount := seenSrcs["192.168.2.20"]
	mu.Unlock()
	if ethCount == 0 || wifiCount == 0 {
		t.Fatalf("expected both adapters to bind their source IPv4s, got eth=%d wifi=%d", ethCount, wifiCount)
	}

	// Starting while subscribed should keep running past idle timeout, and a new Start replaces it.
	_, unsub := mgr.Subscribe()
	_, err = mgr.Start(context.Background(), StartRequest{Target: "1.1.1.1", Adapters: []string{"Wi-Fi"}, MaxHops: 12})
	if err != nil {
		t.Fatalf("Start 2 failed: %v", err)
	}
	time.Sleep(60 * time.Millisecond)
	if !mgr.Status().Running {
		t.Fatalf("expected trace to remain running while subscriber is active")
	}
	st2, err := mgr.Start(context.Background(), StartRequest{Target: "9.9.9.9", Adapters: []string{"Ethernet"}, MaxHops: 8})
	if err != nil {
		t.Fatalf("Start 3 replace failed: %v", err)
	}
	if st2.Target != "9.9.9.9" || st2.MaxHops != 8 || len(st2.Sessions) != 1 || st2.Sessions[0].Adapter != "Ethernet" {
		t.Fatalf("unexpected replaced trace status: %+v", st2)
	}

	// Unsubscribing should trigger idle auto-stop.
	unsub()
	deadline = time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) {
		if !mgr.Status().Running {
			break
		}
		time.Sleep(5 * time.Millisecond)
	}
	if mgr.Status().Running {
		t.Fatalf("expected trace to auto-stop after subscriber disconnected")
	}
}

func TestConcurrentRoundWithSilentHops(t *testing.T) {
	const probeTimeout = 120 * time.Millisecond

	// 8 silent hops sleeping probeTimeout each, followed by 1 router and destination at TTL 10.
	// Sequential probing would take >= 640 ms; concurrent probing finishes in ~80 ms (< 2 * probeTimeout).
	pinger := icmp.PingerFunc(func(src, dst net.IP, ttl int, timeout time.Duration) icmp.Result {
		if ttl <= 8 {
			time.Sleep(timeout)
			return icmp.Result{Status: icmp.StatusTimeout}
		}
		if ttl == 9 {
			return icmp.Result{Status: icmp.StatusTTLExpired, Addr: net.ParseIP("10.0.0.9").To4(), RTT: 2.0}
		}
		return icmp.Result{Status: icmp.StatusOK, Addr: dst, RTT: 5.0}
	})

	mgr := New(Deps{
		Pinger:   pinger,
		Adapters: testAdapters,
	}, WithRoundInterval(time.Millisecond), WithProbeTimeout(probeTimeout))
	defer mgr.Close()

	ch, unsub := mgr.Subscribe()
	defer unsub()

	start := time.Now()
	if _, err := mgr.Start(context.Background(), StartRequest{
		Target:   "1.1.1.1",
		Adapters: []string{"Ethernet"},
		MaxHops:  10,
	}); err != nil {
		t.Fatalf("Start failed: %v", err)
	}

	var st Status
	deadline := time.After(2 * time.Second)
	for {
		st = mgr.Status()
		if len(st.Sessions) == 1 && st.Sessions[0].Rounds >= 1 {
			break
		}
		select {
		case <-ch:
		case <-deadline:
			t.Fatalf("timed out waiting for round 1")
		}
	}
	elapsed := time.Since(start)
	mgr.Stop()

	if elapsed >= 2*probeTimeout {
		t.Fatalf("round with 8 silent hops took %v, expected < %v (2x probeTimeout)", elapsed, 2*probeTimeout)
	}
	if len(st.Sessions[0].Hops) != 10 {
		t.Fatalf("expected 10 hops, got %d", len(st.Sessions[0].Hops))
	}
	if !st.Sessions[0].Reached {
		t.Fatalf("expected Reached=true")
	}
}
