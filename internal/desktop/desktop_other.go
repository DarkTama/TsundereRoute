//go:build !windows

package desktop

import "time"

type SingleInstance struct{}

func AcquireSingleInstance() (*SingleInstance, bool) { return &SingleInstance{}, true }
func (s *SingleInstance) Release()                   {}
func AttachParentConsole()                           {}
func HasConsole() bool                               { return true }
func SystemLanguage() string                         { return "en" }
func RemoveLegacyAutostartTask() error               { return nil }
func IsProcessAlive(pid int) bool                    { return false }
func WaitProcessExit(pid int, d time.Duration) error { return nil }
