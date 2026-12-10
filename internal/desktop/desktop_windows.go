//go:build windows

package desktop

import (
	"errors"
	"fmt"
	"log"
	"os"
	"os/exec"
	"os/user"
	"path/filepath"
	"strings"
	"syscall"
	"time"
	"unicode/utf16"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	kernel32                     = windows.NewLazySystemDLL("kernel32.dll")
	procGetConsoleWindow         = kernel32.NewProc("GetConsoleWindow")
	procGetConsoleProcessList    = kernel32.NewProc("GetConsoleProcessList")
	procAttachConsole            = kernel32.NewProc("AttachConsole")
	procGetUserDefaultUILang     = kernel32.NewProc("GetUserDefaultUILanguage")
	user32                       = windows.NewLazySystemDLL("user32.dll")
	procShowWindow               = user32.NewProc("ShowWindow")
	procGetShellWindow           = user32.NewProc("GetShellWindow")
	procGetWindowThreadProcessId = user32.NewProc("GetWindowThreadProcessId")
	procMessageBoxW              = user32.NewProc("MessageBoxW")
	advapi32                     = windows.NewLazySystemDLL("advapi32.dll")
	procCreateProcessWithTokenW  = advapi32.NewProc("CreateProcessWithTokenW")
)

const (
	swHide             = 0
	attachParentProc   = ^uint32(0) // ATTACH_PARENT_PROCESS (DWORD)-1
	createNoWindow     = 0x08000000
	langIndonesianMask = 0x21 // primary language id for Indonesian
	mbOK               = 0x00000000
	mbIconWarning      = 0x00000030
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

// OpenURL opens a URL in the user's default browser. It goes through
// explorer.exe so the browser starts un-elevated even when we run as admin.
func OpenURL(url string) error {
	cmd := exec.Command("explorer.exe", url)
	return cmd.Start() // explorer exits with 1 even on success; don't Wait
}

// LaunchUnelevated starts exe with args using the un-elevated desktop shell
// token (GetShellWindow -> OpenProcessToken -> DuplicateTokenEx ->
// CreateProcessWithTokenW). If shell-token launch fails, it logs a warning and
// falls back to CreateProcess.
func LaunchUnelevated(exe string, args []string) error {
	if exe == "" {
		return errors.New("executable path cannot be empty")
	}
	if err := launchWithShellToken(exe, args); err == nil {
		return nil
	} else {
		log.Printf("⚠️  LaunchUnelevated: shell-token launch failed (%v); falling back to CreateProcess", err)
	}
	return launchNormal(exe, args)
}

func launchWithShellToken(exe string, args []string) error {
	hwnd, _, _ := procGetShellWindow.Call()
	if hwnd == 0 {
		return errors.New("GetShellWindow returned null")
	}

	var shellPID uint32
	_, _, _ = procGetWindowThreadProcessId.Call(hwnd, uintptr(unsafe.Pointer(&shellPID)))
	if shellPID == 0 {
		return errors.New("GetWindowThreadProcessId returned 0")
	}

	procHandle, err := windows.OpenProcess(windows.PROCESS_QUERY_LIMITED_INFORMATION, false, shellPID)
	if err != nil {
		return fmt.Errorf("OpenProcess(%d): %w", shellPID, err)
	}
	defer windows.CloseHandle(procHandle)

	var shellToken windows.Token
	if err := windows.OpenProcessToken(procHandle, windows.TOKEN_DUPLICATE, &shellToken); err != nil {
		return fmt.Errorf("OpenProcessToken: %w", err)
	}
	defer shellToken.Close()

	var primaryToken windows.Token
	if err := windows.DuplicateTokenEx(
		shellToken,
		windows.MAXIMUM_ALLOWED,
		nil,
		windows.SecurityImpersonation,
		windows.TokenPrimary,
		&primaryToken,
	); err != nil {
		return fmt.Errorf("DuplicateTokenEx: %w", err)
	}
	defer primaryToken.Close()

	exePtr, cmdBuf, dirPtr, err := processLaunchParams(exe, args)
	if err != nil {
		return err
	}

	var si windows.StartupInfo
	si.Cb = uint32(unsafe.Sizeof(si))
	var pi windows.ProcessInformation

	r1, _, callErr := procCreateProcessWithTokenW.Call(
		uintptr(primaryToken),
		0,
		uintptr(unsafe.Pointer(exePtr)),
		uintptr(unsafe.Pointer(&cmdBuf[0])),
		0,
		0,
		uintptr(unsafe.Pointer(dirPtr)),
		uintptr(unsafe.Pointer(&si)),
		uintptr(unsafe.Pointer(&pi)),
	)
	if r1 == 0 {
		return fmt.Errorf("CreateProcessWithTokenW: %w", callErr)
	}
	_ = windows.CloseHandle(pi.Process)
	_ = windows.CloseHandle(pi.Thread)
	return nil
}

func launchNormal(exe string, args []string) error {
	exePtr, cmdBuf, dirPtr, err := processLaunchParams(exe, args)
	if err != nil {
		return err
	}

	var si windows.StartupInfo
	si.Cb = uint32(unsafe.Sizeof(si))
	var pi windows.ProcessInformation

	if err := windows.CreateProcess(
		exePtr,
		&cmdBuf[0],
		nil,
		nil,
		false,
		0,
		nil,
		dirPtr,
		&si,
		&pi,
	); err != nil {
		return fmt.Errorf("CreateProcess: %w", err)
	}
	_ = windows.CloseHandle(pi.Process)
	_ = windows.CloseHandle(pi.Thread)
	return nil
}

func processLaunchParams(exe string, args []string) (*uint16, []uint16, *uint16, error) {
	exePtr, err := windows.UTF16PtrFromString(exe)
	if err != nil {
		return nil, nil, nil, err
	}
	cmdLine := joinArgs(append([]string{exe}, args...))
	cmdBuf, err := windows.UTF16FromString(cmdLine)
	if err != nil {
		return nil, nil, nil, err
	}
	dirPtr, err := windows.UTF16PtrFromString(filepath.Dir(exe))
	if err != nil {
		return nil, nil, nil, err
	}
	return exePtr, cmdBuf, dirPtr, nil
}

// MessageBox displays a modal Windows message box.
func MessageBox(title, text string) {
	tPtr, _ := windows.UTF16PtrFromString(title)
	bPtr, _ := windows.UTF16PtrFromString(text)
	_, _, _ = procMessageBoxW.Call(0, uintptr(unsafe.Pointer(bPtr)), uintptr(unsafe.Pointer(tPtr)), mbOK|mbIconWarning)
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

func isValidStdHandle(f *os.File) bool {
	if f == nil {
		return false
	}
	t, err := windows.GetFileType(windows.Handle(f.Fd()))
	return err == nil && t != windows.FILE_TYPE_UNKNOWN
}

// AttachParentConsole lets a -H windowsgui build print to the terminal it was
// started from (for -version / -action / -h) without clobbering redirected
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
	u := currentWindowsUser()

	xmlPath := filepath.Join(DataDir(), "autostart-task.xml")
	if err := os.WriteFile(xmlPath, utf16WithBOM(taskXML(exe, u)), 0o644); err != nil {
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

func currentWindowsUser() string {
	domain := strings.TrimSpace(os.Getenv("USERDOMAIN"))
	username := strings.TrimSpace(os.Getenv("USERNAME"))
	if username != "" {
		if domain != "" {
			return domain + `\` + username
		}
		return username
	}
	if u, err := user.Current(); err == nil && u.Username != "" {
		return u.Username
	}
	return ""
}

func taskXML(exe, user string) string {
	esc := func(s string) string {
		r := strings.NewReplacer("&", "&amp;", "<", "&lt;", ">", "&gt;", `"`, "&quot;", "'", "&apos;")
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

func hide(cmd *exec.Cmd) {
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true, CreationFlags: createNoWindow}
}
