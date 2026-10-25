//go:build windows

package routing

import (
	"syscall"

	"golang.org/x/sys/windows"
)

var (
	kernel32                  = windows.NewLazySystemDLL("kernel32.dll")
	procSetConsoleCtrlHandler = kernel32.NewProc("SetConsoleCtrlHandler")
	shutdownHooks             []func()
)

// RegisterShutdownHook registers callbacks to run when the console window closes,
// or user logs off, or system shuts down.
func RegisterShutdownHook(fn func()) {
	shutdownHooks = append(shutdownHooks, fn)
}

func init() {
	cb := syscall.NewCallback(func(ctrlType uint32) uintptr {
		// 0: CTRL_C, 1: CTRL_BREAK, 2: CTRL_CLOSE, 5: CTRL_LOGOFF, 6: CTRL_SHUTDOWN
		for _, fn := range shutdownHooks {
			fn()
		}
		return 0
	})
	_, _, _ = procSetConsoleCtrlHandler.Call(cb, 1)
}
