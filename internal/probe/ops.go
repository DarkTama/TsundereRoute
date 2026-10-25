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
	DetectVPN() string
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

func (d *DefaultProbeOps) DetectVPN() string {
	adapters, err := routing.GetAdaptersAddressesNative()
	if err != nil {
		return ""
	}

	// 1. Look for Cloudflare WARP first
	for _, a := range adapters {
		if a.OperStatus == 1 && a.IsVirtualOrTunnel {
			nl := strings.ToLower(a.Name)
			dl := strings.ToLower(a.Description)
			if strings.Contains(nl, "warp") || strings.Contains(dl, "warp") ||
				strings.Contains(nl, "cloudflare") || strings.Contains(dl, "cloudflare") {
				return a.Name
			}
		}
	}

	// 2. Look for other active tunnels
	for _, a := range adapters {
		if a.OperStatus == 1 && a.IsVirtualOrTunnel {
			nl := strings.ToLower(a.Name)
			dl := strings.ToLower(a.Description)
			if strings.Contains(nl, "tailscale") || strings.Contains(dl, "tailscale") ||
				strings.Contains(nl, "wireguard") || strings.Contains(dl, "wireguard") ||
				strings.Contains(nl, "vpn") || strings.Contains(dl, "vpn") {
				return a.Name
			}
		}
	}

	return ""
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
