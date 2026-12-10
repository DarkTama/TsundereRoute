package tray

import (
	"runtime"
	"unsafe"

	"fyne.io/systray"
	"golang.org/x/sys/windows"
	"golang.org/x/sys/windows/registry"
)

var (
	user32                           = windows.NewLazySystemDLL("user32.dll")
	procFindWindow                   = user32.NewProc("FindWindowW")
	procGetDpiForWindow              = user32.NewProc("GetDpiForWindow")
	procSetThreadDpiAwarenessContext = user32.NewProc("SetThreadDpiAwarenessContext")
)

// setTrayIcon shows the state icon, matched to the current taskbar theme and
// DPI. It is called on every refresh, so theme changes are picked up within a
// second.
func setTrayIcon(s iconState) {
	// The backend has no DPI manifest. Make this thread system-aware while
	// systray loads the icon, so Windows picks the size for the real DPI.
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()
	const systemAware = ^uintptr(1) // DPI_AWARENESS_CONTEXT_SYSTEM_AWARE (-2)
	if prev, _, _ := procSetThreadDpiAwarenessContext.Call(systemAware); prev != 0 {
		defer procSetThreadDpiAwarenessContext.Call(prev)
	}
	systray.SetIcon(iconBytes(s, taskbarIsLight(), traySize(taskbarDPI())))
}

// taskbarIsLight reports the Windows (not app) theme; dark when unknown.
func taskbarIsLight() bool {
	k, err := registry.OpenKey(registry.CURRENT_USER,
		`Software\Microsoft\Windows\CurrentVersion\Themes\Personalize`, registry.QUERY_VALUE)
	if err != nil {
		return false
	}
	defer k.Close()
	v, _, err := k.GetIntegerValue("SystemUsesLightTheme")
	return err == nil && v == 1
}

// taskbarDPI returns the DPI of the primary taskbar, or 96 when unknown.
func taskbarDPI() int {
	class, err := windows.UTF16PtrFromString("Shell_TrayWnd")
	if err != nil {
		return 96
	}
	hwnd, _, _ := procFindWindow.Call(uintptr(unsafe.Pointer(class)), 0)
	if hwnd == 0 {
		return 96
	}
	dpi, _, _ := procGetDpiForWindow.Call(hwnd)
	if dpi == 0 {
		return 96
	}
	return int(dpi)
}
