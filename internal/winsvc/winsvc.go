// Package winsvc runs the backend as the "TsundereRoute" Windows service and
// manages its registration.
package winsvc

// Name is the service name and display name.
const Name = "TsundereRoute"

// WTS session change events (winuser.h WTS_*).
const (
	consoleConnect = 0x1
	sessionLogon   = 0x5
	sessionLogoff  = 0x6
	sessionUnlock  = 0x8
)

// App is the running backend as seen by the service control loop.
type App interface {
	// Stop restores route metrics and shuts everything down.
	Stop()
	// SessionChanged reloads the settings of the console user.
	SessionChanged()
	// Done reports a fatal error that ends the service.
	Done() <-chan error
}

// ShouldReload reports whether a session change event can change which user is
// at the console or what their settings are.
func ShouldReload(event uint32) bool {
	switch event {
	case consoleConnect, sessionLogon, sessionLogoff, sessionUnlock:
		return true
	}
	return false
}
