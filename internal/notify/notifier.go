// Package notify carries user notifications from the backend to the UI. The
// backend runs as a service without a desktop, so it only publishes them; the
// UI process shows the Windows toast.
package notify

import "sync"

// Notification kinds.
const (
	KindFailover     = "failover"
	KindFailoverAsk  = "failover_ask"
	KindRecovered    = "recovered"
	KindRecoveredAsk = "recovered_ask"
	KindWifiRoamAsk  = "wifi_roam_ask"
)

// Actions a notification can offer. The UI maps them to POST /api/action.
const (
	ActionSwitchToSecondary = "switch-to-secondary"
	ActionSwitchToPrimary   = "switch-to-primary"
	ActionRoamWifi          = "roam-wifi"
)

// Notification is the payload of the "notification" SSE event. All texts are
// already localized for the active user.
type Notification struct {
	Kind  string `json:"kind"`
	Title string `json:"title"`
	Body  string `json:"body"`
	// Action is empty for informational notifications.
	Action       string `json:"action,omitempty"`
	ActionLabel  string `json:"action_label,omitempty"`
	DismissLabel string `json:"dismiss_label,omitempty"`
	// SSID is the Wi-Fi target of ActionRoamWifi.
	SSID  string `json:"ssid,omitempty"`
	Quote string `json:"quote,omitempty"`
}

// Notifier is the interface for publishing notifications.
type Notifier interface {
	Notify(n Notification) error
}

// Discard drops every notification.
type Discard struct{}

// Notify does nothing.
func (Discard) Notify(Notification) error { return nil }

// Hub fans notifications out to the connected SSE streams.
type Hub struct {
	mu   sync.Mutex
	subs map[chan Notification]struct{}
}

// NewHub creates an empty Hub.
func NewHub() *Hub { return &Hub{subs: make(map[chan Notification]struct{})} }

// Subscribe returns a channel of future notifications and a function that
// removes the subscription.
func (h *Hub) Subscribe() (<-chan Notification, func()) {
	ch := make(chan Notification, 8)
	h.mu.Lock()
	h.subs[ch] = struct{}{}
	h.mu.Unlock()
	return ch, func() {
		h.mu.Lock()
		delete(h.subs, ch)
		h.mu.Unlock()
	}
}

// Notify publishes n without blocking; a subscriber that is not keeping up
// misses it.
func (h *Hub) Notify(n Notification) error {
	h.mu.Lock()
	defer h.mu.Unlock()
	for ch := range h.subs {
		select {
		case ch <- n:
		default:
		}
	}
	return nil
}

// MockNotifier records sent notifications in memory for unit testing
type MockNotifier struct {
	mu   sync.Mutex
	Sent []Notification
}

// NewMockNotifier creates a new mock notifier
func NewMockNotifier() *MockNotifier {
	return &MockNotifier{
		Sent: make([]Notification, 0),
	}
}

// Notify appends the notification to Sent history
func (m *MockNotifier) Notify(n Notification) error {
	m.mu.Lock()
	defer m.mu.Unlock()
	m.Sent = append(m.Sent, n)
	return nil
}

// Last returns the most recent notification or nil
func (m *MockNotifier) Last() *Notification {
	m.mu.Lock()
	defer m.mu.Unlock()
	if len(m.Sent) == 0 {
		return nil
	}
	last := m.Sent[len(m.Sent)-1]
	return &last
}

// Count returns number of notifications sent
func (m *MockNotifier) Count() int {
	m.mu.Lock()
	defer m.mu.Unlock()
	return len(m.Sent)
}

// Clear clears sent history
func (m *MockNotifier) Clear() {
	m.mu.Lock()
	defer m.mu.Unlock()
	m.Sent = m.Sent[:0]
}
