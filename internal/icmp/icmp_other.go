//go:build !windows

package icmp

import (
	"net"
	"time"
)

type systemPinger struct{}

// System returns a stub Pinger on non-Windows platforms (always 1ms OK).
func System() Pinger { return systemPinger{} }

func (systemPinger) Echo(src, dst net.IP, ttl int, timeout time.Duration) Result {
	return Result{Status: StatusOK, RTT: 1.0, OSRTT: 1, Addr: dst}
}
