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
	AdapterGUID        string
	IfIndex            uint32
	OperStatus         uint32
	IPv4               net.IP
	IPv4s              []net.IP
	GatewayIPv4        net.IP
	Metric             int
	UseAutomaticMetric bool
	IfType             uint32
	IsVirtualOrTunnel  bool
}

func isVirtualOrTunnelAdapter(name, desc string, ifType uint32) bool {
	// IF_TYPE_TUNNEL = 131, IF_TYPE_PROP_VIRTUAL = 53, IF_TYPE_PPP = 23
	if ifType == 131 || ifType == 53 || ifType == 23 {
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

// getDefaultGatewaysFromForwardTable returns the lowest-metric IPv4 default
// gateway (0.0.0.0/0) per interface index from the Windows routing table.
func getDefaultGatewaysFromForwardTable() (map[uint32]net.IP, error) {
	var table *windows.MibIpForwardTable2
	if err := windows.GetIpForwardTable2(windows.AF_INET, &table); err != nil {
		return nil, fmt.Errorf("GetIpForwardTable2 failed: %w", err)
	}
	if table == nil {
		return map[uint32]net.IP{}, nil
	}
	defer windows.FreeMibTable(unsafe.Pointer(table))

	type candidate struct {
		gw     net.IP
		metric uint32
	}
	best := make(map[uint32]candidate)
	for _, row := range table.Rows() {
		if row.DestinationPrefix.PrefixLength != 0 {
			continue
		}
		if row.DestinationPrefix.Prefix.Family != windows.AF_INET || row.NextHop.Family != windows.AF_INET {
			continue
		}
		dst := (*windows.RawSockaddrInet4)(unsafe.Pointer(&row.DestinationPrefix.Prefix))
		if dst.Addr != [4]byte{0, 0, 0, 0} {
			continue
		}
		nh := (*windows.RawSockaddrInet4)(unsafe.Pointer(&row.NextHop))
		if nh.Addr == [4]byte{0, 0, 0, 0} {
			continue
		}
		gw := net.IPv4(nh.Addr[0], nh.Addr[1], nh.Addr[2], nh.Addr[3])
		cur, exists := best[row.InterfaceIndex]
		if !exists || row.Metric < cur.metric {
			best[row.InterfaceIndex] = candidate{gw: gw, metric: row.Metric}
		}
	}

	out := make(map[uint32]net.IP, len(best))
	for ifIdx, c := range best {
		out[ifIdx] = c.gw
	}
	return out, nil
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

	gwByIfIndex, gwTableErr := getDefaultGatewaysFromForwardTable()

	var adapters []AdapterDetail
	for addr := (*windows.IpAdapterAddresses)(unsafe.Pointer(&b[0])); addr != nil; addr = addr.Next {
		name := windows.UTF16PtrToString(addr.FriendlyName)
		desc := windows.UTF16PtrToString(addr.Description)
		adapterGUID := windows.BytePtrToString(addr.AdapterName)
		ifIndex := addr.IfIndex
		operStatus := addr.OperStatus

		// IPv4 Unicast
		var ips []net.IP
		for u := addr.FirstUnicastAddress; u != nil; u = u.Next {
			if u.Address.Sockaddr != nil {
				sa := (*windows.RawSockaddrInet4)(unsafe.Pointer(u.Address.Sockaddr))
				if sa.Family == windows.AF_INET {
					ips = append(ips, net.IPv4(sa.Addr[0], sa.Addr[1], sa.Addr[2], sa.Addr[3]))
				}
			}
		}
		var ip net.IP
		if len(ips) > 0 {
			ip = ips[0]
		}

		// Gateway from IPv4 routing table (GetIpForwardTable2), falling back to adapter gateway list only if table query failed.
		var gw net.IP
		if gwTableErr == nil {
			gw = gwByIfIndex[ifIndex]
		} else {
			for g := addr.FirstGatewayAddress; g != nil; g = g.Next {
				if g.Address.Sockaddr != nil {
					sa := (*windows.RawSockaddrInet4)(unsafe.Pointer(g.Address.Sockaddr))
					if sa.Family == windows.AF_INET && sa.Addr != [4]byte{0, 0, 0, 0} {
						gw = net.IPv4(sa.Addr[0], sa.Addr[1], sa.Addr[2], sa.Addr[3])
						break
					}
				}
			}
		}

		met, autoMet, _ := getIpInterfaceMetricNative(ifIndex)
		isVirt := isVirtualOrTunnelAdapter(name, desc, addr.IfType)

		adapters = append(adapters, AdapterDetail{
			Name:               name,
			Description:        desc,
			AdapterGUID:        adapterGUID,
			IfIndex:            ifIndex,
			OperStatus:         operStatus,
			IPv4:               ip,
			IPv4s:              ips,
			GatewayIPv4:        gw,
			Metric:             met,
			UseAutomaticMetric: autoMet,
			IfType:             addr.IfType,
			IsVirtualOrTunnel:  isVirt,
		})
	}

	return adapters, nil
}
