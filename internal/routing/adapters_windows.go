//go:build windows

package routing

import (
	"fmt"
	"net"
	"strings"
	"syscall"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	modIphlpapi             = windows.NewLazySystemDLL("iphlpapi.dll")
	procSetIpInterfaceEntry = modIphlpapi.NewProc("SetIpInterfaceEntry")
)

// AdapterDetail contains comprehensive native Win32 adapter information
type AdapterDetail struct {
	Name               string
	Description        string
	IfIndex            uint32
	OperStatus         uint32
	IPv4               net.IP
	GatewayIPv4        net.IP
	Metric             int
	UseAutomaticMetric bool
	IfType             uint32
	IsVirtualOrTunnel  bool
}

func isVirtualOrTunnelAdapter(name, desc string, ifType uint32) bool {
	// IF_TYPE_TUNNEL = 131, IF_TYPE_PROP_VIRTUAL = 53
	if ifType == 131 || ifType == 53 {
		return true
	}

	nl := strings.ToLower(name)
	dl := strings.ToLower(desc)

	keywords := []string{
		"tunnel", "tap-", "wintun", "hyper-v", "vethernet",
		"virtual", "warp", "cloudflare", "tailscale", "wireguard",
		"vpn", "bluetooth", "local area connection*",
	}

	for _, kw := range keywords {
		if strings.Contains(nl, kw) || strings.Contains(dl, kw) {
			return true
		}
	}

	return false
}

func getIpInterfaceMetricNative(ifIndex uint32) (metric int, autoMetric bool, err error) {
	var row windows.MibIpInterfaceRow
	row.Family = windows.AF_INET
	row.InterfaceIndex = ifIndex
	err = windows.GetIpInterfaceEntry(&row)
	if err != nil {
		return 0, false, err
	}
	return int(row.Metric), row.UseAutomaticMetric != 0, nil
}

func setIpInterfaceMetricNative(ifIndex uint32, metric int, autoMetric bool) error {
	var row windows.MibIpInterfaceRow
	row.Family = windows.AF_INET
	row.InterfaceIndex = ifIndex
	err := windows.GetIpInterfaceEntry(&row)
	if err != nil {
		return fmt.Errorf("GetIpInterfaceEntry failed: %w", err)
	}

	if autoMetric {
		row.UseAutomaticMetric = 1
	} else {
		row.UseAutomaticMetric = 0
		row.Metric = uint32(metric)
	}

	ret, _, callErr := procSetIpInterfaceEntry.Call(uintptr(unsafe.Pointer(&row)))
	if ret != 0 {
		return fmt.Errorf("SetIpInterfaceEntry failed with code %d: %w", ret, callErr)
	}
	return nil
}

// GetAdaptersAddressesNative queries all adapters using native Win32 GetAdaptersAddresses
func GetAdaptersAddressesNative() ([]AdapterDetail, error) {
	flags := uint32(windows.GAA_FLAG_INCLUDE_GATEWAYS | windows.GAA_FLAG_INCLUDE_PREFIX)
	size := uint32(15000)
	var b []byte
	var err error

	for attempts := 0; attempts < 3; attempts++ {
		b = make([]byte, size)
		err = windows.GetAdaptersAddresses(
			windows.AF_INET,
			flags,
			0,
			(*windows.IpAdapterAddresses)(unsafe.Pointer(&b[0])),
			&size,
		)
		if err == nil {
			break
		}
		if err == syscall.ERROR_BUFFER_OVERFLOW || err == windows.ERROR_BUFFER_OVERFLOW {
			size += 4096
			continue
		}
		return nil, fmt.Errorf("GetAdaptersAddresses error: %w", err)
	}
	if err != nil {
		return nil, fmt.Errorf("GetAdaptersAddresses failed: %w", err)
	}

	var adapters []AdapterDetail
	for addr := (*windows.IpAdapterAddresses)(unsafe.Pointer(&b[0])); addr != nil; addr = addr.Next {
		name := windows.UTF16PtrToString(addr.FriendlyName)
		desc := windows.UTF16PtrToString(addr.Description)
		ifIndex := addr.IfIndex
		operStatus := addr.OperStatus

		// IPv4 Unicast
		var ip net.IP
		for u := addr.FirstUnicastAddress; u != nil; u = u.Next {
			if u.Address.Sockaddr != nil {
				sa := (*windows.RawSockaddrInet4)(unsafe.Pointer(u.Address.Sockaddr))
				if sa.Family == windows.AF_INET {
					ip = net.IPv4(sa.Addr[0], sa.Addr[1], sa.Addr[2], sa.Addr[3])
					break
				}
			}
		}

		// Gateway
		var gw net.IP
		for g := addr.FirstGatewayAddress; g != nil; g = g.Next {
			if g.Address.Sockaddr != nil {
				sa := (*windows.RawSockaddrInet4)(unsafe.Pointer(g.Address.Sockaddr))
				if sa.Family == windows.AF_INET {
					gw = net.IPv4(sa.Addr[0], sa.Addr[1], sa.Addr[2], sa.Addr[3])
					break
				}
			}
		}

		met, autoMet, _ := getIpInterfaceMetricNative(ifIndex)
		isVirt := isVirtualOrTunnelAdapter(name, desc, addr.IfType)

		adapters = append(adapters, AdapterDetail{
			Name:               name,
			Description:        desc,
			IfIndex:            ifIndex,
			OperStatus:         operStatus,
			IPv4:               ip,
			GatewayIPv4:        gw,
			Metric:             met,
			UseAutomaticMetric: autoMet,
			IfType:             addr.IfType,
			IsVirtualOrTunnel:  isVirt,
		})
	}

	return adapters, nil
}
