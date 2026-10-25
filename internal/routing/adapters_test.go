package routing

import (
	"runtime"
	"testing"
)

func TestNativeGetAdapters(t *testing.T) {
	if runtime.GOOS != "windows" {
		t.Skip("Windows-only test")
	}

	adapters, err := GetAdaptersAddressesNative()
	if err != nil {
		t.Fatalf("GetAdaptersAddressesNative failed: %v", err)
	}

	foundEthernet := false
	for _, a := range adapters {
		t.Logf("Adapter: %s, Desc: %s, IfIndex: %d, IP: %v, GW: %v, Metric: %d, AutoMetric: %v, Virtual: %v",
			a.Name, a.Description, a.IfIndex, a.IPv4, a.GatewayIPv4, a.Metric, a.UseAutomaticMetric, a.IsVirtualOrTunnel)
		if a.Name == "Ethernet" {
			foundEthernet = true
		}
	}

	if !foundEthernet {
		t.Errorf("expected to find Ethernet adapter")
	}
}
