//go:build windows

package securefs

import (
	"os"
	"path/filepath"
	"strings"
	"testing"

	"golang.org/x/sys/windows"
)

func TestSDDLGrantsOnlySystemAdminsAndInteractive(t *testing.T) {
	for name, sddl := range map[string]string{"file": FileSDDL(), "dir": DirSDDL()} {
		sd, err := windows.SecurityDescriptorFromString(sddl)
		if err != nil {
			t.Fatalf("%s: %v", name, err)
		}
		got := sd.String()
		if !strings.HasPrefix(got, "D:P") || strings.Count(got, "(A;") != 3 {
			t.Errorf("%s: expected a protected DACL with 3 entries, got %s", name, got)
		}
		for _, sid := range []string{";;;SY)", ";;;BA)", ";;;IU)"} {
			if !strings.Contains(got, sid) {
				t.Errorf("%s: missing %s in %s", name, sid, got)
			}
		}
	}
}

func TestSecureFileAppliesDACL(t *testing.T) {
	path := filepath.Join(t.TempDir(), "runtime.json")
	if err := os.WriteFile(path, []byte("{}"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := SecureFile(path); err != nil {
		t.Fatal(err)
	}
	sd, err := windows.GetNamedSecurityInfo(path, windows.SE_FILE_OBJECT, windows.DACL_SECURITY_INFORMATION)
	if err != nil {
		t.Fatal(err)
	}
	got := sd.String()
	for _, ace := range []string{"(A;;FA;;;SY)", "(A;;FA;;;BA)", "(A;;FR;;;IU)"} {
		if !strings.Contains(got, ace) {
			t.Errorf("missing %s in %s", ace, got)
		}
	}
	if strings.Count(got, "(") != 3 {
		t.Errorf("unexpected extra entries: %s", got)
	}
}
