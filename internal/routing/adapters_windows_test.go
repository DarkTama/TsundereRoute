//go:build windows

package routing

import "testing"

func TestIsVirtualOrTunnelAdapter_Table(t *testing.T) {
	tests := []struct {
		name   string
		ifName string
		desc   string
		ifType uint32
		want   bool
	}{
		{"physical ethernet", "Ethernet", "Realtek PCIe GbE Family Controller", 6, false},
		{"physical wifi", "Wi-Fi", "MediaTek Wi-Fi 6E", 71, false},
		{"tunnel ifType 131", "Tunnel", "Some Adapter", 131, true},
		{"prop virtual ifType 53", "Virtual", "Some Adapter", 53, true},
		{"PPP RAS VPN without vpn keyword", "Office Link", "WAN Miniport (IKEv2)", 23, true},
		{"PPP RAS VPN named vpn kantor", "vpn kantor", "WAN Miniport (L2TP)", 23, true},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			if got := isVirtualOrTunnelAdapter(tc.ifName, tc.desc, tc.ifType); got != tc.want {
				t.Errorf("isVirtualOrTunnelAdapter(%q, %q, %d) = %v, want %v", tc.ifName, tc.desc, tc.ifType, got, tc.want)
			}
		})
	}
}
