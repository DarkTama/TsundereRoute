package pingmon

import (
	"context"
	"errors"
	"net"
	"sort"
	"strings"

	"github.com/DarkTama/TsundereRoute/internal/icmp"
	"github.com/DarkTama/TsundereRoute/internal/probe"
	"github.com/DarkTama/TsundereRoute/internal/routing"
	"github.com/DarkTama/TsundereRoute/internal/wifi"
)

// SystemDeps wires the real OS implementations. primaryAdapter supplies the
// currently configured primary adapter name (for the "gateway" keyword).
func SystemDeps(primaryAdapter func() string) Deps {
	return Deps{
		Pinger: icmp.System(),
		LookupIPv4: func(ctx context.Context, host string) ([]net.IP, error) {
			ips, err := net.DefaultResolver.LookupIP(ctx, "ip4", host)
			return ips, err
		},
		SourceIP: func(name string) (net.IP, error) {
			d, err := routing.ResolveAdapterDetail(name)
			if err != nil {
				return nil, err
			}
			if d.IPv4 == nil || d.IPv4.To4() == nil {
				return nil, errors.New("adapter has no IPv4 address")
			}
			return d.IPv4.To4(), nil
		},
		Gateway: func() (net.IP, error) {
			d, err := routing.ResolveAdapterDetail(primaryAdapter())
			if err != nil {
				return nil, err
			}
			if d.GatewayIPv4 == nil || d.GatewayIPv4.To4() == nil {
				return nil, errors.New("primary adapter has no default gateway")
			}
			return d.GatewayIPv4.To4(), nil
		},
		Adapters: func() []string {
			list, err := routing.GetAdaptersAddressesNative()
			if err != nil {
				return nil
			}
			var names []string
			for _, a := range list {
				if a.OperStatus == 1 && a.IPv4 != nil && !strings.HasPrefix(a.IPv4.String(), "169.254.") {
					names = append(names, a.Name)
				}
			}
			sort.Strings(names)
			return names
		},
		IsBlocked: probe.IsWSAEACCES,
	}
}

// WifiSignalFromManager adapts a WifiManager for Deps.WifiSignal.
func WifiSignalFromManager(mgr *wifi.WifiManager) func() (int, bool, error) {
	if mgr == nil {
		return nil
	}
	return func() (int, bool, error) {
		sig, err := mgr.GetCurrentSignal("")
		if err != nil || !sig.Connected {
			return 0, false, err
		}
		return sig.SignalPercent, true, nil
	}
}
