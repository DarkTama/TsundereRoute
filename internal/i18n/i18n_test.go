package i18n

import "testing"

func TestTablesHaveSameKeys(t *testing.T) {
	for k := range en {
		if _, ok := id[k]; !ok {
			t.Errorf("id missing key %q", k)
		}
	}
	for k := range id {
		if _, ok := en[k]; !ok {
			t.Errorf("en missing key %q", k)
		}
	}
}

func TestResolveAndFormat(t *testing.T) {
	SetSystemDefault("id")
	if got := Resolve(""); got != "id" {
		t.Fatalf("Resolve(\"\") = %q, want id", got)
	}
	if got := T("en", "notify.failover.title", "Wi-Fi"); got != "Switched to Wi-Fi" {
		t.Fatalf("got %q", got)
	}
	if got := T("id", "missing.key"); got != "missing.key" {
		t.Fatalf("got %q", got)
	}
}
