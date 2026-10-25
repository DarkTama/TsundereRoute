package probe

import (
	"fmt"
	"net"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/icmp"
)

// systemPinger is the ICMP backend used by DefaultProbeOps.
var systemPinger = icmp.System()

// pingGatewayNative sends one ICMP echo from srcIP to gwIP and returns the
// OS-reported RTT in milliseconds.
func pingGatewayNative(srcIP, gwIP net.IP, timeout time.Duration) (float64, error) {
	if srcIP.To4() == nil || gwIP.To4() == nil {
		return 0, fmt.Errorf("invalid IPv4 addresses: src=%v, gw=%v", srcIP, gwIP)
	}
	if timeout < 100*time.Millisecond {
		timeout = time.Second
	}
	res := systemPinger.Echo(srcIP, gwIP, 0, timeout)
	if res.Status != icmp.StatusOK {
		if res.Err != nil {
			return 0, res.Err
		}
		return 0, fmt.Errorf("ICMP echo failed: %s", res.Status)
	}
	return float64(res.OSRTT), nil
}
