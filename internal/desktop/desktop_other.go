//go:build !windows

package desktop

import (
	"errors"
	"time"
)

// ErrElevationCancelled is returned when the user dismisses the UAC prompt.
var ErrElevationCancelled = errors.New("elevation cancelled by user")

type SingleInstance struct{}

func RelaunchElevated(args []string) error           { return errors.New("not supported") }
func AcquireSingleInstance() (*SingleInstance, bool) { return &SingleInstance{}, true }
func (s *SingleInstance) Release()                   {}
func OpenURL(url string) error                       { return errors.New("not supported") }
func LaunchUnelevated(exe string, args []string) error {
	return errors.New("not supported")
}
func HideOwnConsole()                  {}
func AttachParentConsole()             {}
func HasConsole() bool                 { return true }
func MessageBox(title, text string)    {}
func SystemLanguage() string           { return "en" }
func AutostartEnabled() bool                        { return false }
func SetAutostart(enabled bool) error               { return errors.New("not supported") }
func IsProcessAlive(pid int) bool                    { return false }
func WaitProcessExit(pid int, d time.Duration) error { return nil }
