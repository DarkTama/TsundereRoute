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

func TestQuoteCatalogComplete(t *testing.T) {
	if len(quotesEN) != 8 || len(quotesID) != len(quotesEN) {
		t.Fatalf("categories: en %d, id %d, want 8", len(quotesEN), len(quotesID))
	}
	for c, lines := range quotesEN {
		if len(lines) == 0 || len(quotesID[c]) != len(lines) {
			t.Errorf("%s: en %d lines, id %d", c, len(lines), len(quotesID[c]))
		}
		for i := range lines {
			if Quote("en", c, i) == "" || Quote("id", c, i) == "" {
				t.Errorf("%s[%d] is empty", c, i)
			}
		}
	}
}

func TestNextQuoteNeverRepeats(t *testing.T) {
	prev := NextQuote(QuoteForcePrimary)
	for i := 0; i < 200; i++ {
		got := NextQuote(QuoteForcePrimary)
		if got == prev {
			t.Fatalf("line %d picked twice in a row", got)
		}
		prev = got
	}
}
