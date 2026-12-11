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
	return isWSAError(err, windows.WSAEACCES, 10013, "10013", "WSAEACCES", "access permissions")
}

// IsWSAENETUNREACH checks if the error is or wraps WSAENETUNREACH (10051),
// which Windows returns when a route-based full-tunnel VPN overrides the
// default route so a socket bound to a physical adapter cannot reach the target.
func IsWSAENETUNREACH(err error) bool {
	return isWSAError(err, windows.WSAENETUNREACH, 10051, "10051", "WSAENETUNREACH", "unreachable network")
}

// IsWSAEHOSTUNREACH checks if the error is or wraps WSAEHOSTUNREACH (10065),
// which Windows returns when a socket bound to a physical adapter cannot reach
// the target host due to a VPN routing override or firewall filter.
func IsWSAEHOSTUNREACH(err error) bool {
	return isWSAError(err, windows.WSAEHOSTUNREACH, 10065, "10065", "WSAEHOSTUNREACH", "unreachable host")
}

// IsVPNBlockedError reports whether err is a socket error consistent with a
// VPN tunnel blocking or overriding traffic from a bound physical adapter.
func IsVPNBlockedError(err error) bool {
	return IsWSAEACCES(err) || IsWSAENETUNREACH(err) || IsWSAEHOSTUNREACH(err)
}

func isWSAError(err error, targetErr syscall.Errno, code syscall.Errno, substrings ...string) bool {
	if err == nil {
		return false
	}

	if errors.Is(err, targetErr) || errors.Is(err, code) {
		return true
	}

	var errno syscall.Errno
	if errors.As(err, &errno) && errno == code {
		return true
	}

	var sysErr *os.SyscallError
	if errors.As(err, &sysErr) {
		if errors.Is(sysErr.Err, targetErr) || errors.Is(sysErr.Err, code) {
			return true
		}
	}

	var opErr *net.OpError
	if errors.As(err, &opErr) {
		if errors.Is(opErr.Err, targetErr) || errors.Is(opErr.Err, code) {
			return true
		}
	}

	errStr := err.Error()
	for _, s := range substrings {
		if strings.Contains(errStr, s) {
			return true
		}
	}
	return false
}
