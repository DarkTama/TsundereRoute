//go:build !windows

package routing

import (
	"net"
)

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

func GetAdaptersAddressesNative() ([]AdapterDetail, error) {
	return []AdapterDetail{
		{
			Name:               "Ethernet",
			Description:        "Simulated Ethernet",
			IfIndex:            1,
			OperStatus:         1,
			IPv4:               net.ParseIP("192.168.1.100"),
			IPv4s:              []net.IP{net.ParseIP("192.168.1.100")},
			GatewayIPv4:        net.ParseIP("192.168.1.1"),
			Metric:             10,
			UseAutomaticMetric: false,
			IfType:             6,
		},
		{
			Name:               "Wi-Fi",
			Description:        "Simulated Wi-Fi",
			IfIndex:            2,
			OperStatus:         1,
			IPv4:               net.ParseIP("192.168.2.100"),
			IPv4s:              []net.IP{net.ParseIP("192.168.2.100")},
			GatewayIPv4:        net.ParseIP("192.168.2.1"),
			Metric:             50,
			UseAutomaticMetric: false,
			IfType:             71,
		},
	}, nil
}

func getIpInterfaceMetricNative(ifIndex uint32) (metric int, autoMetric bool, err error) {
	return 20, false, nil
}

func setIpInterfaceMetricNative(ifIndex uint32, metric int, autoMetric bool) error {
	return nil
}
