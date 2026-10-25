//go:build !windows

package notify

// NewNotifier creates the default notifier for non-Windows systems
func NewNotifier() Notifier {
	return &LogNotifier{}
}

// RegisterProtocol is a no-op on non-Windows platforms
func RegisterProtocol(exePath string) error {
	return nil
}

// IsProtocolRegistered returns false on non-Windows platforms
func IsProtocolRegistered() bool {
	return false
}
