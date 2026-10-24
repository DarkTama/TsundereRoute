package routing

import "testing"

func TestResolveAdapterName(t *testing.T) {
	// Should return configured name if unable to resolve or not found
	name, _ := ResolveAdapterName("Ethernet")
	if name == "" {
		t.Error("expected non-empty resolved name")
	}
}
