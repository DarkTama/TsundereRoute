package tray

import (
	"bytes"
	"encoding/binary"
	"image/png"
	"strings"
	"testing"

	"github.com/DarkTama/TsundereRoute/internal/engine"
	"github.com/DarkTama/TsundereRoute/internal/probe"
)

func TestBuildPresentation(t *testing.T) {
	tests := []struct {
		name            string
		sum             engine.Summary
		isAdmin         bool
		lang            string
		wantState       iconState
		wantTooltipSubs []string
		wantStatusSub   string
	}{
		{
			name: "unknown starting",
			sum: engine.Summary{
				ActiveLink:     engine.LinkPrimary,
				PrimaryName:    "Ethernet",
				SecondaryName:  "Wi-Fi",
				PrimaryState:   probe.StateUnknown,
				SecondaryState: probe.StateUnknown,
			},
			isAdmin:         true,
			lang:            "en",
			wantState:       iconIdle,
			wantTooltipSubs: []string{"Starting"},
			wantStatusSub:   "Starting",
		},
		{
			name: "primary healthy green",
			sum: engine.Summary{
				ActiveLink:     engine.LinkPrimary,
				PrimaryName:    "Ethernet",
				SecondaryName:  "Wi-Fi",
				PrimaryState:   probe.StateHealthy,
				SecondaryState: probe.StateHealthy,
				LatencyMs:      12.4,
			},
			isAdmin:         true,
			lang:            "en",
			wantState:       iconOK,
			wantTooltipSubs: []string{"Ethernet", "12 ms"},
			wantStatusSub:   "Using Ethernet · 12 ms",
		},
		{
			name: "primary degraded amber",
			sum: engine.Summary{
				ActiveLink:     engine.LinkPrimary,
				PrimaryName:    "Ethernet",
				SecondaryName:  "Wi-Fi",
				PrimaryState:   probe.StateDegraded,
				SecondaryState: probe.StateHealthy,
				LatencyMs:      145.0,
			},
			isAdmin:         true,
			lang:            "en",
			wantState:       iconFailover,
			wantTooltipSubs: []string{"Ethernet", "145 ms"},
			wantStatusSub:   "degraded",
		},
		{
			name: "failover wifi with ssid amber",
			sum: engine.Summary{
				ActiveLink:     engine.LinkSecondary,
				PrimaryName:    "Ethernet",
				SecondaryName:  "Wi-Fi",
				PrimaryState:   probe.StateDown,
				SecondaryState: probe.StateHealthy,
				ActiveSSID:     "HotspotKu",
				LatencyMs:      33.2,
			},
			isAdmin:         true,
			lang:            "en",
			wantState:       iconFailover,
			wantTooltipSubs: []string{"Wi-Fi", "HotspotKu", "33 ms"},
			wantStatusSub:   "failover",
		},
		{
			name: "all down red",
			sum: engine.Summary{
				ActiveLink:     engine.LinkNone,
				PrimaryName:    "Ethernet",
				SecondaryName:  "Wi-Fi",
				PrimaryState:   probe.StateDown,
				SecondaryState: probe.StateDisconnected,
			},
			isAdmin:         true,
			lang:            "id",
			wantState:       iconDown,
			wantTooltipSubs: []string{"Tidak ada koneksi"},
			wantStatusSub:   "Tidak ada koneksi",
		},
		{
			name: "non-admin preserves health icon and shows readonly status",
			sum: engine.Summary{
				ActiveLink:     engine.LinkPrimary,
				PrimaryName:    "Ethernet",
				SecondaryName:  "Wi-Fi",
				PrimaryState:   probe.StateHealthy,
				SecondaryState: probe.StateHealthy,
				LatencyMs:      8.0,
			},
			isAdmin:         false,
			lang:            "en",
			wantState:       iconOK,
			wantTooltipSubs: []string{"Ethernet", "8 ms"},
			wantStatusSub:   "not admin",
		},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			p := buildPresentation(tc.sum, tc.isAdmin, tc.lang)
			if p.state != tc.wantState {
				t.Fatalf("state = %v, want %v", p.state, tc.wantState)
			}
			for _, sub := range tc.wantTooltipSubs {
				if !strings.Contains(p.tooltip, sub) {
					t.Errorf("tooltip %q missing %q", p.tooltip, sub)
				}
			}
			if len([]rune(p.tooltip)) > 127 {
				t.Errorf("tooltip exceeds 127 runes: %d", len([]rune(p.tooltip)))
			}
			if !strings.Contains(p.status, tc.wantStatusSub) {
				t.Errorf("status %q missing %q", p.status, tc.wantStatusSub)
			}
		})
	}
}

func TestIconBytesValidICO(t *testing.T) {
	for _, s := range []iconState{iconOK, iconFailover, iconDown, iconIdle} {
		for _, light := range []bool{false, true} {
			for _, size := range []int{16, 20, 24, 32} {
				b := iconBytes(s, light, size)
				if typ := binary.LittleEndian.Uint16(b[2:4]); typ != 1 {
					t.Fatalf("icon %v ICO type = %d, want 1", s, typ)
				}
				if count := binary.LittleEndian.Uint16(b[4:6]); count != 2 {
					t.Fatalf("icon %v image count = %d, want 2", s, count)
				}
				for i, want := range []int{size, size * 2} {
					entry := b[6+16*i:]
					length := binary.LittleEndian.Uint32(entry[8:12])
					offset := binary.LittleEndian.Uint32(entry[12:16])
					img, err := png.Decode(bytes.NewReader(b[offset : offset+length]))
					if err != nil {
						t.Fatalf("icon %v entry %d: %v", s, i, err)
					}
					if int(entry[0]) != want || img.Bounds().Dx() != want {
						t.Errorf("icon %v entry %d size = %d, want %d", s, i, img.Bounds().Dx(), want)
					}
				}
			}
		}
	}
}

func TestRenderIconThemeAndStatusDot(t *testing.T) {
	for _, size := range []int{16, 20, 24, 32} {
		dotAt := size - size*3/16 - 1
		for state, want := range stateColors {
			for _, light := range []bool{false, true} {
				img := renderIcon(state, light, size)
				if got := img.NRGBAAt(dotAt, dotAt); got != want {
					t.Errorf("size %d state %v: dot = %v, want %v", size, state, got, want)
				}
				mono := monoOnDark
				if light {
					mono = monoOnLight
				}
				// The top-left input node is solid logo in every size.
				got := img.NRGBAAt(1, 1)
				if got.A == 0 || got.R != mono.R || got.G != mono.G || got.B != mono.B {
					t.Errorf("size %d light=%v: logo pixel = %v, want %v", size, light, got, mono)
				}
			}
		}
	}
}

func TestTraySize(t *testing.T) {
	for dpi, want := range map[int]int{96: 16, 120: 20, 144: 24, 192: 32, 288: 32} {
		if got := traySize(dpi); got != want {
			t.Errorf("traySize(%d) = %d, want %d", dpi, got, want)
		}
	}
}
