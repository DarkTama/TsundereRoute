package notify

import (
	"strings"
	"testing"
)

func TestParseAction(t *testing.T) {
	tests := []struct {
		input    string
		wantCmd  string
		wantSSID string
		wantErr  bool
	}{
		{
			input:   "tsundereroute://action?cmd=switch_secondary",
			wantCmd: "switch_secondary",
			wantErr: false,
		},
		{
			input:    "tsundereroute://action?cmd=roam_wifi&ssid=MyHotspot",
			wantCmd:  "roam_wifi",
			wantSSID: "MyHotspot",
			wantErr:  false,
		},
		{
			input:   "tsundereroute://action?cmd=switch_primary",
			wantCmd: "switch_primary",
			wantErr: false,
		},
		{
			input:   "tsundereroute://action?cmd=ignore",
			wantCmd: "ignore",
			wantErr: false,
		},
		{
			input:   "switch_secondary",
			wantCmd: "switch_secondary",
			wantErr: false,
		},
		{
			input:   "SWITCH_PRIMARY",
			wantCmd: "switch_primary",
			wantErr: false,
		},
		{
			input:   "invalid_command",
			wantErr: true,
		},
		{
			input:   "",
			wantErr: true,
		},
	}

	for _, tt := range tests {
		cmd, ssid, err := ParseAction(tt.input)
		if (err != nil) != tt.wantErr {
			t.Errorf("ParseAction(%q) error = %v, wantErr = %v", tt.input, err, tt.wantErr)
			continue
		}
		if !tt.wantErr {
			if cmd != tt.wantCmd {
				t.Errorf("ParseAction(%q) cmd = %v, wantCmd = %v", tt.input, cmd, tt.wantCmd)
			}
			if ssid != tt.wantSSID {
				t.Errorf("ParseAction(%q) ssid = %v, wantSSID = %v", tt.input, ssid, tt.wantSSID)
			}
		}
	}
}

func TestBuildToastXML(t *testing.T) {
	n := Notification{
		Title:   "🎀 TsundereRoute - Jalur Kabel Ngambek!",
		Message: "Ethernet lagi 100% RTO tuh! Mau pinjem kuota hotspot kamu gak, baka?!",
		Actions: []ActionButton{
			{Text: "⚡ Switch Now", URL: "tsundereroute://action?cmd=switch_secondary"},
			{Text: "🛑 Ignore", URL: "tsundereroute://action?cmd=ignore"},
		},
	}

	xml := BuildToastXML(n)

	if !strings.Contains(xml, "<toast>") || !strings.Contains(xml, "</toast>") {
		t.Errorf("expected <toast> root tag, got:\n%s", xml)
	}
	if !strings.Contains(xml, "🎀 TsundereRoute - Jalur Kabel Ngambek!") {
		t.Errorf("expected title in xml, got:\n%s", xml)
	}
	if !strings.Contains(xml, "tsundereroute://action?cmd=switch_secondary") {
		t.Errorf("expected action URL in xml, got:\n%s", xml)
	}
	if !strings.Contains(xml, "🛑 Ignore") {
		t.Errorf("expected ignore button in xml, got:\n%s", xml)
	}
}

func TestMockNotifier(t *testing.T) {
	mock := NewMockNotifier()
	if mock.Count() != 0 {
		t.Fatalf("expected count 0, got %d", mock.Count())
	}

	n1 := Notification{Title: "Title 1", Message: "Msg 1"}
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
