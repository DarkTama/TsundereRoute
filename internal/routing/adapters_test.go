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

	for _, a := range adapters {
		t.Logf("Adapter: %s, Desc: %s, IfIndex: %d, Virtual: %v", a.Name, a.Description, a.IfIndex, a.IsVirtualOrTunnel)
	}

	// Adapter names depend on the machine (CI runners have no "Ethernet"), so only require that some exist.
	if len(adapters) == 0 {
		t.Errorf("expected at least one adapter")
	}
}
