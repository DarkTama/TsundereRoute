package probe

import (
	"fmt"
	"net"

	"github.com/DarkTama/TsundereRoute/internal/routing"
)

// BestInterfaceAdapter returns the currently up adapter selected by the OS routing
// table for reaching dstIP.
func (d *DefaultProbeOps) BestInterfaceAdapter(dstIP net.IP) (string, uint32, error) {
	bestIdx, err := getBestInterfaceNative(dstIP)
	if err != nil {
		return "", 0, err
	}
	adapters, err := routing.GetAdaptersAddressesNative()
	if err != nil {
		return "", 0, err
	}
	name, idx, ok := matchBestInterfaceVPN(bestIdx, 0, adapters)
	if !ok {
		return "", 0, fmt.Errorf("best interface %d not found or down", bestIdx)
	}
	return name, idx, nil
}

// detectVPNForProbe prefers the OS best-route adapter for the first IPv4 probe target
// when it differs from physicalIfIndex, falling back to adapter heuristics otherwise.
func detectVPNForProbe(ops ProbeOps, physicalIfIndex uint32, targets []string) (string, uint32) {
	if dstIP := firstIPv4ProbeHost(targets); dstIP != nil {
		name, ifIdx, err := ops.BestInterfaceAdapter(dstIP)
		if err == nil && ifIdx != 0 && ifIdx != physicalIfIndex && name != "" {
			return name, ifIdx
		}
	}
	return ops.DetectVPN()
}

// detectVPNFromBestInterface resolves bestIdx against adapters, falling back to
// adapter-list VPN detection if bestIdx fails, matches physicalIfIndex, or is not up.
func detectVPNFromBestInterface(
	bestIdx uint32,
	bestErr error,
	physicalIfIndex uint32,
	adapters []routing.AdapterDetail,
	checkNCSI func(uint32) (bool, error),
) (string, uint32) {
	if bestErr == nil {
		if name, idx, ok := matchBestInterfaceVPN(bestIdx, physicalIfIndex, adapters); ok {
			return name, idx
		}
	}
	return detectVPNFromAdapters(adapters, checkNCSI)
}

func matchBestInterfaceVPN(bestIfIndex, physicalIfIndex uint32, adapters []routing.AdapterDetail) (string, uint32, bool) {
	if bestIfIndex == 0 || bestIfIndex == physicalIfIndex {
		return "", 0, false
	}
	for i := range adapters {
		a := &adapters[i]
		if a.IfIndex == bestIfIndex && a.OperStatus == 1 {
			return a.Name, a.IfIndex, true
		}
	}
	return "", 0, false
}

func firstIPv4ProbeHost(targets []string) net.IP {
	for _, target := range targets {
		host := target
		if h, _, err := net.SplitHostPort(target); err == nil {
			host = h
		}
		if ip := net.ParseIP(host); ip != nil {
			if ip4 := ip.To4(); ip4 != nil {
				return ip4
			}
		}
	}
	return nil
}
