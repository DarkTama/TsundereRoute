//go:build !windows

package winsvc

import "errors"

var errUnsupported = errors.New("the Windows service is only available on Windows")

// IsService is always false outside Windows.
func IsService() (bool, error) { return false, nil }

// Run is only available on Windows.
func Run(func() (App, error)) error { return errUnsupported }

// Install is only available on Windows.
func Install(string) error { return errUnsupported }

// Uninstall is only available on Windows.
func Uninstall() error { return errUnsupported }

// Start is only available on Windows.
func Start() error { return errUnsupported }

// Stop is only available on Windows.
func Stop() error { return errUnsupported }
