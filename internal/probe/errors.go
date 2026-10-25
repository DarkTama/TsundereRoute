package probe

import (
	"errors"
	"net"
	"os"
	"strings"
	"syscall"

	"golang.org/x/sys/windows"
)

// IsWSAEACCES checks if the error is or wraps WSAEACCES (10013),
// which Windows returns when a socket bound to a physical adapter is blocked
// by a VPN tunnel (e.g. Cloudflare WARP WFP filter) or firewall.
func IsWSAEACCES(err error) bool {
	if err == nil {
		return false
	}

	if errors.Is(err, windows.WSAEACCES) || errors.Is(err, syscall.Errno(10013)) {
		return true
	}

	var errno syscall.Errno
	if errors.As(err, &errno) && errno == 10013 {
		return true
	}

	var sysErr *os.SyscallError
	if errors.As(err, &sysErr) {
		if errors.Is(sysErr.Err, windows.WSAEACCES) || errors.Is(sysErr.Err, syscall.Errno(10013)) {
			return true
		}
	}

	var opErr *net.OpError
	if errors.As(err, &opErr) {
		if errors.Is(opErr.Err, windows.WSAEACCES) || errors.Is(opErr.Err, syscall.Errno(10013)) {
			return true
		}
	}

	errStr := err.Error()
	return strings.Contains(errStr, "10013") ||
		strings.Contains(errStr, "WSAEACCES") ||
		strings.Contains(errStr, "access permissions")
}
