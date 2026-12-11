//go:build windows

package probe

import (
	"fmt"
	"net"
	"unsafe"

	"golang.org/x/sys/windows"
)

var procGetBestInterfaceEx = modIphlpapi.NewProc("GetBestInterfaceEx")

func getBestInterfaceNative(dstIP net.IP) (uint32, error) {
	ip4 := dstIP.To4()
	if ip4 == nil {
		return 0, fmt.Errorf("best interface requires IPv4 address")
	}
	sa := windows.RawSockaddrInet4{
		Family: windows.AF_INET,
		Addr:   [4]byte{ip4[0], ip4[1], ip4[2], ip4[3]},
	}
	var bestIfIndex uint32
	r1, _, _ := procGetBestInterfaceEx.Call(
		uintptr(unsafe.Pointer(&sa)),
		uintptr(unsafe.Pointer(&bestIfIndex)),
	)
	if r1 != 0 {
		return 0, windows.Errno(r1)
	}
	return bestIfIndex, nil
}
