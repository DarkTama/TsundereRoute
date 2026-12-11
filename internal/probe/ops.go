package probe

import (
	"context"
	"net"
	"strings"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/routing"
)

// ProbeOps defines the OS-level operations required by the Prober
type ProbeOps interface {
	GetAdapterDetail(name string) (*routing.AdapterDetail, error)
	PingGateway(srcIP, gwIP net.IP, timeout time.Duration) (float64, error)
	CheckNCSI(ifIndex uint32) (bool, error)
	DetectVPN() (name string, ifIndex uint32)
	DialTarget(ctx context.Context, localIP net.IP, target string, timeout time.Duration) (float64, error)
}

// DefaultProbeOps provides the default real implementation for ProbeOps
type DefaultProbeOps struct{}

func (d *DefaultProbeOps) GetAdapterDetail(name string) (*routing.AdapterDetail, error) {
	return routing.ResolveAdapterDetail(name)
}

func (d *DefaultProbeOps) PingGateway(srcIP, gwIP net.IP, timeout time.Duration) (float64, error) {
	return pingGatewayNative(srcIP, gwIP, timeout)
}

func (d *DefaultProbeOps) CheckNCSI(ifIndex uint32) (bool, error) {
	return checkNCSIForInterfaceNative(ifIndex)
}

func (d *DefaultProbeOps) DetectVPN() (string, uint32) {
	adapters, err := routing.GetAdaptersAddressesNative()
	if err != nil {
		return "", 0
	}
	return detectVPNFromAdapters(adapters, d.CheckNCSI)
}

func detectVPNFromAdapters(adapters []routing.AdapterDetail, checkNCSI func(uint32) (bool, error)) (string, uint32) {
	isWarp := func(a *routing.AdapterDetail) bool {
		nl := strings.ToLower(a.Name)
		dl := strings.ToLower(a.Description)
		return strings.Contains(nl, "warp") || strings.Contains(dl, "warp") ||
			strings.Contains(nl, "cloudflare") || strings.Contains(dl, "cloudflare")
	}
	isOtherVPN := func(a *routing.AdapterDetail) bool {
		nl := strings.ToLower(a.Name)
		dl := strings.ToLower(a.Description)
		return a.IfType == 23 ||
			strings.Contains(nl, "tailscale") || strings.Contains(dl, "tailscale") ||
			strings.Contains(nl, "wireguard") || strings.Contains(dl, "wireguard") ||
			strings.Contains(nl, "vpn") || strings.Contains(dl, "vpn")
	}

	// 1. Look for Cloudflare WARP first, then 2. other active tunnels (including up PPP/RAS VPNs).
	if name, idx := pickActiveVPN(adapters, isWarp, checkNCSI); name != "" {
		return name, idx
	}
	return pickActiveVPN(adapters, isOtherVPN, checkNCSI)
}

func pickActiveVPN(adapters []routing.AdapterDetail, match func(*routing.AdapterDetail) bool, checkNCSI func(uint32) (bool, error)) (string, uint32) {
	var fallback *routing.AdapterDetail
	for i := range adapters {
		a := &adapters[i]
		if a.OperStatus != 1 || !a.IsVirtualOrTunnel || !match(a) {
			continue
		}
		if checkNCSI != nil {
			if ok, _ := checkNCSI(a.IfIndex); ok {
				return a.Name, a.IfIndex
			}
		}
		if fallback == nil {
			fallback = a
		}
	}
	if fallback != nil {
		return fallback.Name, fallback.IfIndex
	}
	return "", 0
}

func (d *DefaultProbeOps) DialTarget(ctx context.Context, localIP net.IP, target string, timeout time.Duration) (float64, error) {
	addr := target
	if !strings.Contains(addr, ":") {
		addr = net.JoinHostPort(addr, "53")
	}

	start := time.Now()
	dialer := &net.Dialer{
		LocalAddr: &net.TCPAddr{
			IP: localIP,
		},
		Timeout: timeout,
	}

	conn, err := dialer.DialContext(ctx, "tcp", addr)
	if err != nil {
		return 0, err
	}
	_ = conn.Close()
	latency := float64(time.Since(start).Microseconds()) / 1000.0
	return latency, nil
}
