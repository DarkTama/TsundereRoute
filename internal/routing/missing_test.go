package routing

import (
	"errors"
	"testing"
)

func fakeAdapters(t *testing.T, list []AdapterDetail, err error) {
	t.Helper()
	old := listAdapters
	listAdapters = func() ([]AdapterDetail, error) { return list, err }
	t.Cleanup(func() { listAdapters = old })
}

func TestApplyPairSkipsMissingAdapter(t *testing.T) {
	fakeAdapters(t, []AdapterDetail{{Name: "Wi-Fi", IfIndex: 2, IfType: 71}}, nil)
	var set []string
	m := &MetricManager{}
	m.SetMetricHook(func(name string, _ int) error { set = append(set, name); return nil })

	for _, primary := range []string{"", "  ", "Ethernet"} {
		set = nil
		if err := m.ApplyPair(primary, 10, "Wi-Fi", 15); err != nil {
			t.Fatalf("primary %q: %v", primary, err)
		}
		if len(set) != 1 || set[0] != "Wi-Fi" {
			t.Fatalf("primary %q: set %v, want only Wi-Fi", primary, set)
		}
		m.BackupOriginalMetrics(primary, "Wi-Fi")
		if _, hasPrimary, _, hasSecondary := m.GetOriginalMetrics(); hasPrimary || !hasSecondary {
			t.Fatalf("primary %q: backup primary=%v secondary=%v", primary, hasPrimary, hasSecondary)
		}
	}

	// A real failure on an adapter that exists is still reported.
	m.SetMetricHook(func(string, int) error { return errors.New("netsh failed") })
	if err := m.ApplyPair("", 10, "Wi-Fi", 15); err == nil {
		t.Fatal("expected the secondary's error")
	}

	// So is a failed adapter query: it does not mean the adapter is missing.
	fakeAdapters(t, nil, errors.New("query failed"))
	if err := m.SetInterfaceMetric("Wi-Fi", 15); err == nil {
		t.Fatal("expected an error when adapters cannot be listed")
	}
}

func TestHasPhysicalEthernet(t *testing.T) {
	wifiAndVirtual := []AdapterDetail{
		{Name: "Wi-Fi", IfType: 71},
		{Name: "vEthernet", IfType: 6, IsVirtualOrTunnel: true},
		{Name: "vpn kantor", IfType: 23, IsVirtualOrTunnel: true},
	}
	fakeAdapters(t, wifiAndVirtual, nil)
	if HasPhysicalEthernet() {
		t.Error("virtual Ethernet and PPP adapters must not count")
	}
	fakeAdapters(t, append(wifiAndVirtual, AdapterDetail{Name: "Ethernet", IfType: 6}), nil)
	if !HasPhysicalEthernet() {
		t.Error("expected physical Ethernet")
	}
	fakeAdapters(t, nil, errors.New("query failed"))
	if !HasPhysicalEthernet() {
		t.Error("a failed query must keep the Ethernet default")
	}
}
