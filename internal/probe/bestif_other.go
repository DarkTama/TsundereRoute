//go:build !windows

package probe

import (
	"fmt"
	"net"
)

func getBestInterfaceNative(dstIP net.IP) (uint32, error) {
	return 0, fmt.Errorf("GetBestInterfaceEx is only supported on Windows")
}
