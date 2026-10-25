//go:build windows

package probe

import (
	"fmt"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	modIphlpapi                                = windows.NewLazySystemDLL("iphlpapi.dll")
	procGetNetworkConnectivityHintForInterface = modIphlpapi.NewProc("GetNetworkConnectivityHintForInterface")
)

type nlNetworkConnectivityHint struct {
	ConnectivityLevel    uint32
	ConnectivityCost     uint32
	ApproachingDataLimit uint8
	OverDataLimit        uint8
	Roaming              uint8
	Padding              uint8
}

const (
	networkConnectivityLevelHintInternetAccess = 3
)

func checkNCSIForInterfaceNative(ifIndex uint32) (bool, error) {
	if procGetNetworkConnectivityHintForInterface.Find() != nil {
		return false, fmt.Errorf("GetNetworkConnectivityHintForInterface not supported")
	}

	var hint nlNetworkConnectivityHint
	ret, _, err := procGetNetworkConnectivityHintForInterface.Call(
		uintptr(ifIndex),
		uintptr(unsafe.Pointer(&hint)),
	)
	if ret != 0 {
		return false, fmt.Errorf("GetNetworkConnectivityHintForInterface failed with code %d: %w", ret, err)
	}

	return hint.ConnectivityLevel == networkConnectivityLevelHintInternetAccess, nil
}
