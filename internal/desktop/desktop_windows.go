//go:build windows

package desktop

import (
	"errors"
	"fmt"
	"os"
	"strings"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/sysexec"
	"golang.org/x/sys/windows"
)

var (
	kernel32                 = windows.NewLazySystemDLL("kernel32.dll")
	procGetConsoleWindow     = kernel32.NewProc("GetConsoleWindow")
	procAttachConsole        = kernel32.NewProc("AttachConsole")
	procGetUserDefaultUILang = kernel32.NewProc("GetUserDefaultUILanguage")
)

const (
	attachParentProc   = ^uint32(0) // ATTACH_PARENT_PROCESS (DWORD)-1
	langIndonesianMask = 0x21       // primary language id for Indonesian
)

// SingleInstance holds a named mutex; a second launch sees ok == false.
type SingleInstance struct{ h windows.Handle }

// AcquireSingleInstance creates the app-wide mutex. ok is false when another
// instance (the service or a dev instance, in any session) already owns it.
func AcquireSingleInstance() (inst *SingleInstance, ok bool) {
	name, _ := windows.UTF16PtrFromString(`Global\` + AppName + `-instance`)
	h, err := windows.CreateMutex(nil, false, name)
	if err != nil {
		if errors.Is(err, windows.ERROR_ALREADY_EXISTS) || errors.Is(err, windows.ERROR_ACCESS_DENIED) {
			if h != 0 {
				_ = windows.CloseHandle(h)
			}
			return nil, false
		}
		// Could not create the mutex at all: don't block startup on it.
		return &SingleInstance{}, true
	}
	return &SingleInstance{h: h}, true
}

// Release frees the mutex so a relaunch can take over.
func (s *SingleInstance) Release() {
	if s != nil && s.h != 0 {
		_ = windows.CloseHandle(s.h)
		s.h = 0
	}
}

func isValidStdHandle(f *os.File) bool {
	if f == nil {
		return false
	}
	t, err := windows.GetFileType(windows.Handle(f.Fd()))
	return err == nil && t != windows.FILE_TYPE_UNKNOWN
}

// AttachParentConsole lets a -H windowsgui build print to the terminal it was
// started from (for -version / -service / -h) without clobbering redirected
// stdout/stderr pipes or files.
func AttachParentConsole() {
	stdoutValid := isValidStdHandle(os.Stdout)
	stderrValid := isValidStdHandle(os.Stderr)
	if stdoutValid && stderrValid {
		return
	}
	hwnd, _, _ := procGetConsoleWindow.Call()
	if hwnd == 0 {
		if r, _, _ := procAttachConsole.Call(uintptr(attachParentProc)); r == 0 {
			return
		}
	}
	if f, err := os.OpenFile("CONOUT$", os.O_WRONLY, 0); err == nil {
		if !stdoutValid {
			os.Stdout = f
		}
		if !stderrValid {
			os.Stderr = f
		}
	}
}

// HasConsole reports whether this process has a writable console or redirected stdout.
func HasConsole() bool {
	hwnd, _, _ := procGetConsoleWindow.Call()
	return hwnd != 0 || isValidStdHandle(os.Stdout)
}

// SystemLanguage returns "id" when the Windows display language is
// Indonesian, otherwise "en".
func SystemLanguage() string {
	r, _, _ := procGetUserDefaultUILang.Call()
	if uint16(r)&0x3ff == langIndonesianMask {
		return "id"
	}
	return "en"
}

// RemoveLegacyAutostartTask deletes the logon task that releases before the
// Windows service used for autostart. A missing task is not an error.
func RemoveLegacyAutostartTask() error {
	if sysexec.Command("schtasks.exe", "/Query", "/TN", AppName).Run() != nil {
		return nil
	}
	out, err := sysexec.Command("schtasks.exe", "/Delete", "/TN", AppName, "/F").CombinedOutput()
	if err != nil {
		return fmt.Errorf("schtasks delete: %v: %s", err, strings.TrimSpace(string(out)))
	}
	return nil
}

// IsProcessAlive reports whether pid refers to a currently running process.
// When OpenProcess returns ERROR_ACCESS_DENIED (e.g. an elevated process checked
// by an unelevated caller), it returns true.
func IsProcessAlive(pid int) bool {
	if pid <= 0 {
		return false
	}
	h, err := windows.OpenProcess(windows.PROCESS_QUERY_LIMITED_INFORMATION, false, uint32(pid))
	if err != nil {
		return errors.Is(err, windows.ERROR_ACCESS_DENIED)
	}
	defer windows.CloseHandle(h)

	var code uint32
	if err := windows.GetExitCodeProcess(h, &code); err != nil {
		return true
	}
	const stillActive = 259 // STILL_ACTIVE
	return code == stillActive
}

// WaitProcessExit waits up to timeout for pid to exit. It returns nil when
// the process exits (or is already gone, or inaccessible due to elevation),
// and an error if it is still running after timeout.
func WaitProcessExit(pid int, timeout time.Duration) error {
	if pid <= 0 {
		return nil
	}
	h, err := windows.OpenProcess(windows.SYNCHRONIZE|windows.PROCESS_QUERY_LIMITED_INFORMATION, false, uint32(pid))
	if err != nil {
		if errors.Is(err, windows.ERROR_ACCESS_DENIED) {
			return nil
		}
		return nil
	}
	defer windows.CloseHandle(h)

	ms := uint32(0)
	if timeout > 0 {
		ms = uint32(timeout.Milliseconds())
	}
	ev, err := windows.WaitForSingleObject(h, ms)
	if err != nil {
		return err
	}
	if ev != windows.WAIT_OBJECT_0 {
		return fmt.Errorf("process %d did not exit within %s", pid, timeout)
	}
	return nil
}
