//go:build windows

package desktop

import (
	"bytes"
	"encoding/xml"
	"io"
	"path/filepath"
	"strings"
	"testing"
	"unicode/utf16"
)

func TestResolveUIExePath(t *testing.T) {
	exeDir := `C:\Program Files\TsundereRoute`
	uiSub := filepath.Join(exeDir, "ui", UIExeName)
	uiRoot := filepath.Join(exeDir, UIExeName)
	custom := `D:\Dev\TsundereRoute.UI.exe`

	tests := []struct {
		name    string
		env     string
		present map[string]bool
		want    string
		wantOK  bool
	}{
		{
			name:    "env override wins",
			env:     `"` + custom + `"`,
			present: map[string]bool{custom: true, uiSub: true, uiRoot: true},
			want:    custom,
			wantOK:  true,
		},
		{
			name:    "installer ui subfolder beats root",
			env:     "",
			present: map[string]bool{uiSub: true, uiRoot: true},
			want:    uiSub,
			wantOK:  true,
		},
		{
			name:    "falls back to exe dir root",
			env:     "",
			present: map[string]bool{uiRoot: true},
			want:    uiRoot,
			wantOK:  true,
		},
		{
			name:    "missing env falls back to installer layout",
			env:     `Z:\missing\TsundereRoute.UI.exe`,
			present: map[string]bool{uiSub: true},
			want:    uiSub,
			wantOK:  true,
		},
		{
			name:    "none exist",
			env:     "",
			present: map[string]bool{},
			want:    "",
			wantOK:  false,
		},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			got, ok := ResolveUIExePath(
				exeDir,
				func(k string) string {
					if k == "TSUNDEREROUTE_UI_PATH" {
						return tc.env
					}
					return ""
				},
				func(p string) bool { return tc.present[p] },
			)
			if ok != tc.wantOK || got != tc.want {
				t.Fatalf("ResolveUIExePath() = (%q, %v), want (%q, %v)", got, ok, tc.want, tc.wantOK)
			}
		})
	}
}

func TestTaskXMLValidAndHighestAvailable(t *testing.T) {
	exe := `C:\Program Files\Tsundere & Co\TsundereRoute.exe`
	user := `PC\DarkTama`
	raw := taskXML(exe, user)

	// Parse XML (strip UTF-16 declaration for Go's UTF-8 xml.Decoder).
	utf8XML := strings.Replace(raw, `encoding="UTF-16"`, `encoding="UTF-8"`, 1)

	type parsedTask struct {
		XMLName xml.Name `xml:"Task"`
		Version string   `xml:"version,attr"`
		Trigger struct {
			UserID string `xml:"LogonTrigger>UserId"`
			Delay  string `xml:"LogonTrigger>Delay"`
		} `xml:"Triggers"`
		Principal struct {
			UserID    string `xml:"Principal>UserId"`
			LogonType string `xml:"Principal>LogonType"`
			RunLevel  string `xml:"Principal>RunLevel"`
		} `xml:"Principals"`
		Exec struct {
			Command   string `xml:"Exec>Command"`
			Arguments string `xml:"Exec>Arguments"`
			WorkDir   string `xml:"Exec>WorkingDirectory"`
		} `xml:"Actions"`
	}

	var pt parsedTask
	dec := xml.NewDecoder(strings.NewReader(utf8XML))
	dec.CharsetReader = func(charset string, input io.Reader) (io.Reader, error) {
		return input, nil
	}
	if err := dec.Decode(&pt); err != nil {
		t.Fatalf("taskXML invalid XML: %v\n%s", err, raw)
	}

	if pt.Version != "1.2" {
		t.Errorf("Version = %q, want 1.2", pt.Version)
	}
	if pt.Principal.RunLevel != "HighestAvailable" {
		t.Errorf("RunLevel = %q, want HighestAvailable", pt.Principal.RunLevel)
	}
	if pt.Principal.LogonType != "InteractiveToken" {
		t.Errorf("LogonType = %q, want InteractiveToken", pt.Principal.LogonType)
	}
	if pt.Trigger.UserID != user || pt.Principal.UserID != user {
		t.Errorf("UserId mismatch: trigger=%q principal=%q want=%q", pt.Trigger.UserID, pt.Principal.UserID, user)
	}
	if pt.Exec.Command != exe {
		t.Errorf("Command = %q, want %q", pt.Exec.Command, exe)
	}
	if pt.Exec.Arguments != "-background" {
		t.Errorf("Arguments = %q, want -background", pt.Exec.Arguments)
	}
	if pt.Exec.WorkDir != filepath.Dir(exe) {
		t.Errorf("WorkingDirectory = %q, want %q", pt.Exec.WorkDir, filepath.Dir(exe))
	}

	// Verify UTF-16LE BOM encoding round-trips cleanly.
	encoded := utf16WithBOM(raw)
	if len(encoded) < 2 || !bytes.Equal(encoded[:2], []byte{0xFF, 0xFE}) {
		t.Fatalf("missing UTF-16LE BOM")
	}
	u16 := make([]uint16, (len(encoded)-2)/2)
	for i := range u16 {
		u16[i] = uint16(encoded[2+2*i]) | uint16(encoded[3+2*i])<<8
	}
	decoded := string(utf16.Decode(u16))
	if decoded != raw {
		t.Fatalf("UTF-16 round-trip mismatch")
	}
}
