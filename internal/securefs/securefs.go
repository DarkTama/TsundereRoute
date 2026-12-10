// Package securefs restricts the service's files under %ProgramData%, where
// ordinary users can otherwise create files and folders.
package securefs

import (
	"os"
	"path/filepath"
)

// SIDs in SDDL form: SYSTEM, BUILTIN\Administrators and INTERACTIVE.
const (
	sidSystem      = "SY"
	sidAdmins      = "BA"
	sidInteractive = "S-1-5-4"
)

// FileSDDL grants SYSTEM and Administrators full control and logged-on users
// read access, inheriting nothing.
func FileSDDL() string {
	return "D:P(A;;FA;;;" + sidSystem + ")(A;;FA;;;" + sidAdmins + ")(A;;FR;;;" + sidInteractive + ")"
}

// DirSDDL is the directory form of FileSDDL: the same rights, inherited by
// everything inside, with logged-on users also allowed to list the folder.
func DirSDDL() string {
	return "D:P(A;OICI;FA;;;" + sidSystem + ")(A;OICI;FA;;;" + sidAdmins + ")(A;OICI;0x1200a9;;;" + sidInteractive + ")"
}

// DataDir returns %ProgramData%\TsundereRoute.
func DataDir() string {
	pd := os.Getenv("ProgramData")
	if pd == "" {
		pd = `C:\ProgramData`
	}
	return filepath.Join(pd, "TsundereRoute")
}
