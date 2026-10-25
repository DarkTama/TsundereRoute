//go:build !windows

package probe

import (
	"fmt"
	"net"
	"time"
)

func pingGatewayNative(srcIP, gwIP net.IP, timeout time.Duration) (float64, error) {
	return 1.0, nil
}

func checkNCSIForInterfaceNative(ifIndex uint32) (bool, error) {
	return true, nil
}
