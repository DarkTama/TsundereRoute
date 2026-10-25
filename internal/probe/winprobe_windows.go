//go:build windows

package probe

import (
	"encoding/binary"
	"fmt"
	"net"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	modIphlpapi = windows.NewLazySystemDLL("iphlpapi.dll")
	procIcmpCreateFile  = modIphlpapi.NewProc("IcmpCreateFile")
	procIcmpCloseHandle = modIphlpapi.NewProc("IcmpCloseHandle")
	procIcmpSendEcho2Ex = modIphlpapi.NewProc("IcmpSendEcho2Ex")
	procGetNetworkConnectivityHintForInterface = modIphlpapi.NewProc("GetNetworkConnectivityHintForInterface")
)

type ipOptionInformation struct {
	Ttl         uint8
	Tos         uint8
	Flags       uint8
	OptionsSize uint8
	OptionsData uintptr
}

type icmpEchoReply struct {
	Address       uint32
	Status        uint32
	RoundTripTime uint32
	DataSize      uint16
	Reserved      uint16
	Data          uintptr
	Options       ipOptionInformation
}

func pingGatewayNative(srcIP, gwIP net.IP, timeout time.Duration) (float64, error) {
	src4 := srcIP.To4()
	gw4 := gwIP.To4()
	if src4 == nil || gw4 == nil {
		return 0, fmt.Errorf("invalid IPv4 addresses: src=%v, gw=%v", srcIP, gwIP)
	}

	h, _, err := procIcmpCreateFile.Call()
	if h == uintptr(windows.InvalidHandle) || h == 0 {
		return 0, fmt.Errorf("IcmpCreateFile failed: %w", err)
	}
	defer procIcmpCloseHandle.Call(h)

	srcDW := binary.LittleEndian.Uint32(src4)
	gwDW := binary.LittleEndian.Uint32(gw4)

	reqData := []byte("TsundereRouteGatewayPing")
	replyBuf := make([]byte, 1024)

	timeoutMs := uint32(timeout.Milliseconds())
	if timeoutMs < 100 {
		timeoutMs = 1000
	}

	ret, _, callErr := procIcmpSendEcho2Ex.Call(
		h,
		0,
		0,
		0,
		uintptr(srcDW),
		uintptr(gwDW),
		uintptr(unsafe.Pointer(&reqData[0])),
		uintptr(len(reqData)),
		0,
		uintptr(unsafe.Pointer(&replyBuf[0])),
		uintptr(len(replyBuf)),
		uintptr(timeoutMs),
	)

	if ret == 0 {
		return 0, fmt.Errorf("ICMP echo failed: %w", callErr)
	}

	reply := (*icmpEchoReply)(unsafe.Pointer(&replyBuf[0]))
	if reply.Status != 0 {
		return 0, fmt.Errorf("ICMP echo status failure: %d", reply.Status)
	}

	return float64(reply.RoundTripTime), nil
}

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
