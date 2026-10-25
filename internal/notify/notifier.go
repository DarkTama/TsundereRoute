package notify

import (
	"encoding/xml"
	"errors"
	"fmt"
	"log"
	"net/url"
	"strings"
	"sync"
)

// ActionButton represents an interactive button on a Windows Toast Notification
type ActionButton struct {
	Text string `json:"text"`
	URL  string `json:"url"`
}

// Notification represents a toast notification payload
type Notification struct {
	Title   string         `json:"title"`
	Message string         `json:"message"`
	Actions []ActionButton `json:"actions,omitempty"`
}

// Notifier is the interface for triggering notifications
type Notifier interface {
	Notify(n Notification) error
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

// LogNotifier logs notifications to stdout
type LogNotifier struct{}

// Notify logs notification details
func (l *LogNotifier) Notify(n Notification) error {
	log.Printf("[NOTIFY] %s: %s (actions: %d)", n.Title, n.Message, len(n.Actions))
	return nil
}

// ParseAction extracts command and optional parameters from a URI or CLI string
func ParseAction(raw string) (cmd string, ssid string, err error) {
	raw = strings.TrimSpace(raw)
	if raw == "" {
		return "", "", errors.New("empty action string")
	}

	if strings.HasPrefix(raw, "tsundereroute://") || strings.HasPrefix(raw, "tsundereroute:") {
		u, parseErr := url.Parse(raw)
		if parseErr != nil {
			return "", "", fmt.Errorf("invalid action URL: %w", parseErr)
		}
		q := u.Query()
		cmd = strings.ToLower(strings.TrimSpace(q.Get("cmd")))
		ssid = strings.TrimSpace(q.Get("ssid"))
	} else if strings.Contains(raw, "?") {
		parts := strings.SplitN(raw, "?", 2)
		vals, parseErr := url.ParseQuery(parts[1])
		if parseErr != nil {
			return "", "", fmt.Errorf("invalid query in action: %w", parseErr)
		}
		cmd = strings.ToLower(strings.TrimSpace(vals.Get("cmd")))
		ssid = strings.TrimSpace(vals.Get("ssid"))
	} else {
		cmd = strings.ToLower(raw)
	}

	switch cmd {
	case "switch_secondary", "switch_primary", "roam_wifi", "ignore":
		return cmd, ssid, nil
	default:
		return "", "", fmt.Errorf("unknown action command: %q (expected 'switch_secondary', 'switch_primary', 'roam_wifi', or 'ignore')", cmd)
	}
}

// BuildToastXML formats a ToastGeneric XML string
func BuildToastXML(n Notification) string {
	var b strings.Builder
	b.WriteString("<toast>\n")
	b.WriteString("  <visual>\n")
	b.WriteString("    <binding template=\"ToastGeneric\">\n")

	var titleEscaped strings.Builder
	_ = xml.EscapeText(&titleEscaped, []byte(n.Title))
	b.WriteString(fmt.Sprintf("      <text>%s</text>\n", titleEscaped.String()))

	var msgEscaped strings.Builder
	_ = xml.EscapeText(&msgEscaped, []byte(n.Message))
	b.WriteString(fmt.Sprintf("      <text>%s</text>\n", msgEscaped.String()))

	b.WriteString("    </binding>\n")
	b.WriteString("  </visual>\n")

	if len(n.Actions) > 0 {
		b.WriteString("  <actions>\n")
		for _, a := range n.Actions {
			var labelEscaped strings.Builder
			_ = xml.EscapeText(&labelEscaped, []byte(a.Text))
			var urlEscaped strings.Builder
			_ = xml.EscapeText(&urlEscaped, []byte(a.URL))
			b.WriteString(fmt.Sprintf("    <action content=\"%s\" activationType=\"protocol\" arguments=\"%s\"/>\n",
				labelEscaped.String(), urlEscaped.String()))
		}
		b.WriteString("  </actions>\n")
	}

	b.WriteString("</toast>")
	return b.String()
}
