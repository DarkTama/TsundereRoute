//go:build windows

package wifi

import (
	"fmt"
	"strings"
	"unsafe"

	"github.com/DarkTama/TsundereRoute/internal/routing"
	"golang.org/x/sys/windows"
)

const (
	wlanClientVersion2              = 2
	wlanMaxNameLength               = 256
	wlanMaxPhyTypeNumber            = 8
	wlanInterfaceStateConnected     = 1
	wlanIntfOpcodeCurrentConnection = 7
	wlanIntfOpcodeRSSI              = 0x10000102
	wlanAvailableNetworkConnected   = 0x00000001
	wlanAvailableNetworkHasProfile  = 0x00000002
)

var (
	modWlanapi                      = windows.NewLazySystemDLL("wlanapi.dll")
	procWlanOpenHandle              = modWlanapi.NewProc("WlanOpenHandle")
	procWlanCloseHandle             = modWlanapi.NewProc("WlanCloseHandle")
	procWlanEnumInterfaces          = modWlanapi.NewProc("WlanEnumInterfaces")
	procWlanQueryInterface          = modWlanapi.NewProc("WlanQueryInterface")
	procWlanScan                    = modWlanapi.NewProc("WlanScan")
	procWlanGetAvailableNetworkList = modWlanapi.NewProc("WlanGetAvailableNetworkList")
	procWlanFreeMemory              = modWlanapi.NewProc("WlanFreeMemory")
)

type wlanInterfaceInfo struct {
	InterfaceGuid           windows.GUID
	StrInterfaceDescription [wlanMaxNameLength]uint16
	IsState                 uint32
}

type wlanInterfaceInfoList struct {
	NumberOfItems uint32
	Index         uint32
	InterfaceInfo [1]wlanInterfaceInfo
}

type dot11SSID struct {
	SSIDLength uint32
	SSID       [32]byte
}

type wlanAssociationAttributes struct {
	Dot11Ssid         dot11SSID
	Dot11BssType      uint32
	Dot11Bssid        [6]byte
	Dot11PhyType      uint32
	Dot11PhyIndex     uint32
	WlanSignalQuality uint32
	RxRate            uint32
	TxRate            uint32
}

type wlanSecurityAttributes struct {
	SecurityEnabled    int32
	OneXEnabled        int32
	Dot11AuthAlgorithm uint32
	Dot11CipherAlgo    uint32
}

type wlanConnectionAttributes struct {
	IsState                   uint32
	WlanConnectionMode        uint32
	ProfileName               [wlanMaxNameLength]uint16
	WlanAssociationAttributes wlanAssociationAttributes
	WlanSecurityAttributes    wlanSecurityAttributes
}

type wlanAvailableNetwork struct {
	StrProfileName           [wlanMaxNameLength]uint16
	Dot11Ssid                dot11SSID
	Dot11BssType             uint32
	NumberOfBssids           uint32
	NetworkConnectable       int32
	WlanNotConnectableReason uint32
	NumberOfPhyTypes         uint32
	Dot11PhyTypes            [wlanMaxPhyTypeNumber]uint32
	MorePhyTypes             int32
	WlanSignalQuality        uint32
	SecurityEnabled          int32
	Dot11DefaultAuthAlgo     uint32
	Dot11DefaultCipherAlgo   uint32
	Flags                    uint32
	Reserved                 uint32
}

type wlanAvailableNetworkList struct {
	NumberOfItems uint32
	Index         uint32
	Network       [1]wlanAvailableNetwork
}

func resolveWlanInterfaceMatcher(iface string) (wantGUID windows.GUID, hasWantGUID bool, wantDesc string, ok bool) {
	if iface == "" {
		return windows.GUID{}, false, "", true
	}
	detail, err := routing.ResolveAdapterDetail(iface)
	if err != nil || detail == nil {
		return windows.GUID{}, false, "", false
	}
	if detail.AdapterGUID != "" {
		if g, err := windows.GUIDFromString(detail.AdapterGUID); err == nil {
			wantGUID = g
			hasWantGUID = true
		}
	}
	return wantGUID, hasWantGUID, detail.Description, true
}

func matchWlanInterface(items []wlanInterfaceInfo, iface string, wantGUID windows.GUID, hasWantGUID bool, wantDesc string, preferConnected bool) *wlanInterfaceInfo {
	if iface == "" {
		for i := range items {
			if items[i].IsState == wlanInterfaceStateConnected {
				return &items[i]
			}
		}
		if !preferConnected && len(items) > 0 {
			return &items[0]
		}
		return nil
	}
	for i := range items {
		inf := &items[i]
		if hasWantGUID && inf.InterfaceGuid == wantGUID {
			return inf
		}
		if !hasWantGUID && wantDesc != "" {
			desc := windows.UTF16ToString(inf.StrInterfaceDescription[:])
			if strings.EqualFold(desc, wantDesc) {
				return inf
			}
		}
	}
	return nil
}

func wlanError(op string, code uintptr) error {
	if code == uintptr(windows.ERROR_ACCESS_DENIED) {
		return fmt.Errorf("%s failed: %w (code %d)", op, ErrVisibilityDenied, code)
	}
	return fmt.Errorf("%s failed with code %d", op, code)
}

func scanVisibleNetworksNative(iface string, triggerScan bool) ([]VisibleNetwork, error) {
	if err := modWlanapi.Load(); err != nil {
		return nil, fmt.Errorf("load wlanapi.dll: %w", err)
	}

	wantGUID, hasWantGUID, wantDesc, ok := resolveWlanInterfaceMatcher(iface)
	if !ok {
		return nil, fmt.Errorf("wifi adapter %q not found", iface)
	}

	var negotiated uint32
	var handle windows.Handle
	ret, _, _ := procWlanOpenHandle.Call(
		uintptr(wlanClientVersion2),
		0,
		uintptr(unsafe.Pointer(&negotiated)),
		uintptr(unsafe.Pointer(&handle)),
	)
	if ret != 0 {
		return nil, wlanError("WlanOpenHandle", ret)
	}
	defer procWlanCloseHandle.Call(uintptr(handle), 0)

	var listPtr unsafe.Pointer
	ret, _, _ = procWlanEnumInterfaces.Call(
		uintptr(handle),
		0,
		uintptr(unsafe.Pointer(&listPtr)),
	)
	if ret != 0 {
		return nil, wlanError("WlanEnumInterfaces", ret)
	}
	if listPtr == nil {
		return nil, fmt.Errorf("WlanEnumInterfaces returned nil")
	}
	defer procWlanFreeMemory.Call(uintptr(listPtr))

	list := (*wlanInterfaceInfoList)(listPtr)
	if list.NumberOfItems == 0 {
		return nil, fmt.Errorf("no WLAN interfaces available")
	}

	items := unsafe.Slice(&list.InterfaceInfo[0], list.NumberOfItems)
	target := matchWlanInterface(items, iface, wantGUID, hasWantGUID, wantDesc, false)
	if target == nil {
		return nil, fmt.Errorf("WLAN interface %q not found", iface)
	}

	if triggerScan {
		// Best-effort async scan request; results may lag by one cycle.
		_, _, _ = procWlanScan.Call(
			uintptr(handle),
			uintptr(unsafe.Pointer(&target.InterfaceGuid)),
			0,
			0,
			0,
		)
	}

	var netListPtr unsafe.Pointer
	ret, _, _ = procWlanGetAvailableNetworkList.Call(
		uintptr(handle),
		uintptr(unsafe.Pointer(&target.InterfaceGuid)),
		0,
		0,
		uintptr(unsafe.Pointer(&netListPtr)),
	)
	if ret != 0 {
		return nil, wlanError("WlanGetAvailableNetworkList", ret)
	}
	if netListPtr == nil {
		return []VisibleNetwork{}, nil
	}
	defer procWlanFreeMemory.Call(uintptr(netListPtr))

	netList := (*wlanAvailableNetworkList)(netListPtr)
	return parseWlanAvailableNetworkList(netList), nil
}

func parseWlanAvailableNetworkList(netList *wlanAvailableNetworkList) []VisibleNetwork {
	if netList == nil || netList.NumberOfItems == 0 {
		return []VisibleNetwork{}
	}
	items := unsafe.Slice(&netList.Network[0], netList.NumberOfItems)
	parsed := make([]VisibleNetwork, 0, len(items))
	for i := range items {
		item := &items[i]
		ssidLen := int(item.Dot11Ssid.SSIDLength)
		if ssidLen == 0 {
			continue
		}
		if ssidLen > len(item.Dot11Ssid.SSID) {
			ssidLen = len(item.Dot11Ssid.SSID)
		}
		ssid := string(item.Dot11Ssid.SSID[:ssidLen])
		hasProfile := (item.Flags&wlanAvailableNetworkHasProfile) != 0 ||
			windows.UTF16ToString(item.StrProfileName[:]) != ""
		connected := (item.Flags & wlanAvailableNetworkConnected) != 0
		parsed = append(parsed, VisibleNetwork{
			SSID:          ssid,
			SignalPercent: clampSignalPercent(int(item.WlanSignalQuality)),
			HasProfile:    hasProfile,
			Connected:     connected,
		})
	}
	return dedupeVisibleNetworks(parsed)
}

// queryCurrentSignalNative queries the Windows Native Wifi API for the current
// connection's signal quality (0-100) and RSSI (dBm, if available).
// When iface is empty, the first connected WLAN interface is queried.
func queryCurrentSignalNative(iface string) (SignalInfo, error) {
	if err := modWlanapi.Load(); err != nil {
		return SignalInfo{}, nil
	}

	wantGUID, hasWantGUID, wantDesc, ok := resolveWlanInterfaceMatcher(iface)
	if !ok {
		return SignalInfo{}, nil
	}

	var negotiated uint32
	var handle windows.Handle
	ret, _, _ := procWlanOpenHandle.Call(
		uintptr(wlanClientVersion2),
		0,
		uintptr(unsafe.Pointer(&negotiated)),
		uintptr(unsafe.Pointer(&handle)),
	)
	if ret != 0 {
		// ERROR_SERVICE_NOT_ACTIVE (1062) or ERROR_SERVICE_DOES_NOT_EXIST (1060):
		// treat missing/stopped WLAN service as no Wi-Fi connection.
		if ret == uintptr(windows.ERROR_SERVICE_NOT_ACTIVE) || ret == uintptr(windows.ERROR_SERVICE_DOES_NOT_EXIST) {
			return SignalInfo{}, nil
		}
		return SignalInfo{}, fmt.Errorf("WlanOpenHandle failed with code %d", ret)
	}
	defer procWlanCloseHandle.Call(uintptr(handle), 0)

	var listPtr unsafe.Pointer
	ret, _, _ = procWlanEnumInterfaces.Call(
		uintptr(handle),
		0,
		uintptr(unsafe.Pointer(&listPtr)),
	)
	if ret != 0 || listPtr == nil {
		if ret != 0 {
			return SignalInfo{}, fmt.Errorf("WlanEnumInterfaces failed with code %d", ret)
		}
		return SignalInfo{}, nil
	}
	defer procWlanFreeMemory.Call(uintptr(listPtr))

	list := (*wlanInterfaceInfoList)(listPtr)
	if list.NumberOfItems == 0 {
		return SignalInfo{}, nil
	}

	items := unsafe.Slice(&list.InterfaceInfo[0], list.NumberOfItems)
	target := matchWlanInterface(items, iface, wantGUID, hasWantGUID, wantDesc, true)

	if target == nil || target.IsState != wlanInterfaceStateConnected {
		return SignalInfo{}, nil
	}

	return queryInterfaceSignal(handle, target.InterfaceGuid)
}

func queryInterfaceSignal(handle windows.Handle, guid windows.GUID) (SignalInfo, error) {
	var dataSize uint32
	var dataPtr unsafe.Pointer
	ret, _, _ := procWlanQueryInterface.Call(
		uintptr(handle),
		uintptr(unsafe.Pointer(&guid)),
		uintptr(wlanIntfOpcodeCurrentConnection),
		0,
		uintptr(unsafe.Pointer(&dataSize)),
		uintptr(unsafe.Pointer(&dataPtr)),
		0,
	)
	if ret != 0 || dataPtr == nil {
		// ERROR_INVALID_STATE means the interface disconnected between enum and query.
		if ret == uintptr(windows.ERROR_INVALID_STATE) {
			return SignalInfo{}, nil
		}
		if ret != 0 {
			return SignalInfo{}, fmt.Errorf("WlanQueryInterface(current_connection) failed with code %d", ret)
		}
		return SignalInfo{}, nil
	}
	defer procWlanFreeMemory.Call(uintptr(dataPtr))

	if uintptr(dataSize) < unsafe.Sizeof(wlanConnectionAttributes{}) {
		return SignalInfo{}, fmt.Errorf("WlanQueryInterface(current_connection) returned short buffer: %d", dataSize)
	}

	attrs := (*wlanConnectionAttributes)(dataPtr)
	if attrs.IsState != wlanInterfaceStateConnected {
		return SignalInfo{}, nil
	}

	sig := SignalInfo{
		Connected:     true,
		SignalPercent: clampSignalPercent(int(attrs.WlanAssociationAttributes.WlanSignalQuality)),
	}

	// Best-effort RSSI query on the already-open handle and interface GUID.
	var rssiSize uint32
	var rssiPtr unsafe.Pointer
	r2, _, _ := procWlanQueryInterface.Call(
		uintptr(handle),
		uintptr(unsafe.Pointer(&guid)),
		uintptr(wlanIntfOpcodeRSSI),
		0,
		uintptr(unsafe.Pointer(&rssiSize)),
		uintptr(unsafe.Pointer(&rssiPtr)),
		0,
	)
	if r2 == 0 && rssiPtr != nil {
		defer procWlanFreeMemory.Call(uintptr(rssiPtr))
		if rssiSize >= 4 {
			sig.RSSIdBm = int(*(*int32)(rssiPtr))
			sig.HasRSSI = true
		}
	}

	return sig, nil
}
