//go:build windows

package desktop

import (
	"path/filepath"
	"testing"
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
