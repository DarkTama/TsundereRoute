package winsvc

import "testing"

func TestShouldReload(t *testing.T) {
	want := map[uint32]bool{1: true, 2: false, 5: true, 6: true, 7: false, 8: true, 9: false}
	for event, reload := range want {
		if got := ShouldReload(event); got != reload {
			t.Errorf("ShouldReload(%d) = %v, want %v", event, got, reload)
		}
	}
}
