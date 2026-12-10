package notify

import (
	"encoding/json"
	"testing"
)

func TestNotificationSerialization(t *testing.T) {
	data, err := json.Marshal(Notification{
		Kind: KindWifiRoamAsk, Title: "T", Body: "B",
		Action: ActionRoamWifi, ActionLabel: "Connect", DismissLabel: "Not now", SSID: "Hotspot",
	})
	if err != nil {
		t.Fatal(err)
	}
	want := `{"kind":"wifi_roam_ask","title":"T","body":"B","action":"roam-wifi","action_label":"Connect","dismiss_label":"Not now","ssid":"Hotspot"}`
	if string(data) != want {
		t.Fatalf("got %s\nwant %s", data, want)
	}

	// Informational notifications omit the optional fields.
	data, err = json.Marshal(Notification{Kind: KindRecovered, Title: "T", Body: "B"})
	if err != nil {
		t.Fatal(err)
	}
	if want := `{"kind":"recovered","title":"T","body":"B"}`; string(data) != want {
		t.Fatalf("got %s, want %s", data, want)
	}
}

func TestHubFanOutAndUnsubscribe(t *testing.T) {
	h := NewHub()
	a, cancelA := h.Subscribe()
	b, cancelB := h.Subscribe()
	defer cancelB()

	_ = h.Notify(Notification{Title: "one"})
	if got := (<-a).Title; got != "one" {
		t.Fatalf("a got %q", got)
	}
	if got := (<-b).Title; got != "one" {
		t.Fatalf("b got %q", got)
	}

	cancelA()
	// A full subscriber must never block the publisher.
	for i := 0; i < 100; i++ {
		_ = h.Notify(Notification{Title: "two"})
	}
	select {
	case n := <-a:
		t.Fatalf("unsubscribed channel received %+v", n)
	default:
	}
}

func TestMockNotifier(t *testing.T) {
	mock := NewMockNotifier()
	if mock.Count() != 0 {
		t.Fatalf("expected count 0, got %d", mock.Count())
	}

	n1 := Notification{Title: "Title 1", Body: "Msg 1"}
	if err := mock.Notify(n1); err != nil {
		t.Fatalf("mock.Notify failed: %v", err)
	}

	if mock.Count() != 1 {
		t.Fatalf("expected count 1, got %d", mock.Count())
	}
	if mock.Last().Title != "Title 1" {
		t.Fatalf("expected Last().Title == 'Title 1', got %s", mock.Last().Title)
	}

	mock.Clear()
	if mock.Count() != 0 {
		t.Fatalf("expected count 0 after clear, got %d", mock.Count())
	}
	if mock.Last() != nil {
		t.Fatalf("expected nil after clear, got %v", mock.Last())
	}
}
