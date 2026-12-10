//go:build windows

package desktop

import (
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"syscall"
	"unicode/utf16"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	kernel32                  = windows.NewLazySystemDLL("kernel32.dll")
	procGetConsoleWindow      = kernel32.NewProc("GetConsoleWindow")
	procGetConsoleProcessList = kernel32.NewProc("GetConsoleProcessList")
	procAttachConsole         = kernel32.NewProc("AttachConsole")
	procGetUserDefaultUILang  = kernel32.NewProc("GetUserDefaultUILanguage")
	user32                    = windows.NewLazySystemDLL("user32.dll")
	procShowWindow            = user32.NewProc("ShowWindow")
)

const (
	swHide             = 0
	attachParentProc   = ^uint32(0) // ATTACH_PARENT_PROCESS (DWORD)-1
	createNoWindow     = 0x08000000
	langIndonesianMask = 0x21 // primary language id for Indonesian
)

// RelaunchElevated starts a copy of this executable with the same arguments
// through the UAC "runas" verb. It returns ErrElevationCancelled when the user
// declines the prompt.
func RelaunchElevated(args []string) error {
	exe, err := os.Executable()
	if err != nil {
		return err
	}
	cwd, _ := os.Getwd()
	verb, _ := windows.UTF16PtrFromString("runas")
	file, _ := windows.UTF16PtrFromString(exe)
	params, _ := windows.UTF16PtrFromString(joinArgs(args))
	dir, _ := windows.UTF16PtrFromString(cwd)
	err = windows.ShellExecute(0, verb, file, params, dir, windows.SW_SHOWNORMAL)
	if errors.Is(err, windows.ERROR_CANCELLED) {
		return ErrElevationCancelled
	}
	return err
}

// ErrElevationCancelled is returned when the user dismisses the UAC prompt.
var ErrElevationCancelled = errors.New("elevation cancelled by user")

func joinArgs(args []string) string {
	quoted := make([]string, len(args))
	for i, a := range args {
		quoted[i] = syscall.EscapeArg(a)
	}
	return strings.Join(quoted, " ")
}

// SingleInstance holds a named mutex; a second launch sees ok == false.
type SingleInstance struct{ h windows.Handle }

// AcquireSingleInstance creates the app-wide mutex. ok is false when another
// instance (in this login session) already owns it.
func AcquireSingleInstance() (inst *SingleInstance, ok bool) {
	name, _ := windows.UTF16PtrFromString(`Local\` + AppName + `-instance`)
	h, err := windows.CreateMutex(nil, false, name)
	if err != nil {
		if errors.Is(err, windows.ERROR_ALREADY_EXISTS) {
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

// OpenURL opens a URL in the user's default browser. It goes through
// explorer.exe so the browser starts un-elevated even when we run as admin.
func OpenURL(url string) error {
	cmd := exec.Command("explorer.exe", url)
	return cmd.Start() // explorer exits with 1 even on success; don't Wait
}

// HideOwnConsole hides the console window when this process is the only one
// attached to it (i.e. it was started by double-click / autostart, not from a
// terminal). Builds made with -H windowsgui have no console and skip this.
func HideOwnConsole() {
	hwnd, _, _ := procGetConsoleWindow.Call()
	if hwnd == 0 {
		return
	}
	var pids [2]uint32
	n, _, _ := procGetConsoleProcessList.Call(uintptr(unsafe.Pointer(&pids[0])), 2)
	if n == 1 {
		procShowWindow.Call(hwnd, swHide)
	}
}

// AttachParentConsole lets a -H windowsgui build print to the terminal it was
// started from (for -version / -action / -h).
func AttachParentConsole() {
	hwnd, _, _ := procGetConsoleWindow.Call()
	if hwnd != 0 {
		return
	}
	if r, _, _ := procAttachConsole.Call(uintptr(attachParentProc)); r == 0 {
		return
	}
	if f, err := os.OpenFile("CONOUT$", os.O_WRONLY, 0); err == nil {
		os.Stdout = f
		os.Stderr = f
	}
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

// ---- Autostart via Task Scheduler ----
//
// A logon task with "highest privileges" starts the app elevated without a
// UAC prompt on every login, which a Run registry key cannot do.

const taskName = AppName

// AutostartEnabled reports whether the logon task exists.
func AutostartEnabled() bool {
	cmd := exec.Command("schtasks.exe", "/Query", "/TN", taskName)
	hide(cmd)
	return cmd.Run() == nil
}

// SetAutostart creates or removes the logon task. Creating it requires admin.
func SetAutostart(enabled bool) error {
	if !enabled {
		if !AutostartEnabled() {
			return nil
		}
		cmd := exec.Command("schtasks.exe", "/Delete", "/TN", taskName, "/F")
		hide(cmd)
		if out, err := cmd.CombinedOutput(); err != nil {
			return fmt.Errorf("schtasks delete: %v: %s", err, strings.TrimSpace(string(out)))
		}
		return nil
	}

	exe, err := os.Executable()
	if err != nil {
		return err
	}
	if real, err := filepath.EvalSymlinks(exe); err == nil {
		exe = real
	}
	user := os.Getenv("USERDOMAIN") + `\` + os.Getenv("USERNAME")

	xmlPath := filepath.Join(DataDir(), "autostart-task.xml")
	if err := os.WriteFile(xmlPath, utf16WithBOM(taskXML(exe, user)), 0o644); err != nil {
		return err
	}
	defer os.Remove(xmlPath)

	cmd := exec.Command("schtasks.exe", "/Create", "/TN", taskName, "/XML", xmlPath, "/F")
	hide(cmd)
	if out, err := cmd.CombinedOutput(); err != nil {
		return fmt.Errorf("schtasks create: %v: %s", err, strings.TrimSpace(string(out)))
	}
	return nil
}

func taskXML(exe, user string) string {
	esc := func(s string) string {
		r := strings.NewReplacer("&", "&amp;", "<", "&lt;", ">", "&gt;", `"`, "&quot;")
		return r.Replace(s)
	}
	return `<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>Start TsundereRoute network failover in the tray at login.</Description></RegistrationInfo>
  <Triggers>
    <LogonTrigger><Enabled>true</Enabled><UserId>` + esc(user) + `</UserId><Delay>PT10S</Delay></LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author"><UserId>` + esc(user) + `</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec><Command>` + esc(exe) + `</Command><Arguments>-background</Arguments><WorkingDirectory>` + esc(filepath.Dir(exe)) + `</WorkingDirectory></Exec>
  </Actions>
</Task>`
}

func utf16WithBOM(s string) []byte {
	u := utf16.Encode([]rune(s))
	b := make([]byte, 2+2*len(u))
	b[0], b[1] = 0xFF, 0xFE
	for i, c := range u {
		b[2+2*i] = byte(c)
		b[3+2*i] = byte(c >> 8)
	}
	return b
}

func hide(cmd *exec.Cmd) {
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true, CreationFlags: createNoWindow}
}
