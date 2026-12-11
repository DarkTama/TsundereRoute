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
	BestInterfaceAdapter(dstIP net.IP) (name string, ifIndex uint32, err error)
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
	isPPP := func(a *routing.AdapterDetail) bool {
		return a.IfType == 23
	}
	isKeywordVPN := func(a *routing.AdapterDetail) bool {
		nl := strings.ToLower(a.Name)
		dl := strings.ToLower(a.Description)
		return isPPP(a) ||
			strings.Contains(nl, "tailscale") || strings.Contains(dl, "tailscale") ||
			strings.Contains(nl, "wireguard") || strings.Contains(dl, "wireguard") ||
			strings.Contains(nl, "vpn") || strings.Contains(dl, "vpn")
	}
	isAnyVirtual := func(a *routing.AdapterDetail) bool {
		return true
	}

	// 1. Cloudflare WARP (with or without NCSI fallback).
	if name, idx, _ := pickActiveVPN(adapters, isWarp, checkNCSI, true); name != "" {
		return name, idx
	}
	// 2. Keyword/PPP VPN with NCSI Internet wins over generic virtual adapters.
	if name, idx, _ := pickActiveVPN(adapters, isKeywordVPN, checkNCSI, false); name != "" {
		return name, idx
	}
	// 3. Generic virtual/tunnel adapters (e.g. Cisco AnyConnect, PANGP) require
	// NCSI Internet so idle Hyper-V vEthernet/ZeroTier/Tailscale are never picked.
	if name, idx, _ := pickActiveVPN(adapters, isAnyVirtual, checkNCSI, false); name != "" {
		return name, idx
	}
	// 4. Non-NCSI fallback is allowed only for RAS PPP adapters (IfType 23),
	// never for Tailscale/WireGuard/generic "vpn" adapters without an exit route.
	name, idx, _ := pickActiveVPN(adapters, isPPP, checkNCSI, true)
	return name, idx
}

func pickActiveVPN(
	adapters []routing.AdapterDetail,
	match func(*routing.AdapterDetail) bool,
	checkNCSI func(uint32) (bool, error),
	allowFallback bool,
) (name string, ifIndex uint32, ncsiOK bool) {
	var fallback *routing.AdapterDetail
	for i := range adapters {
		a := &adapters[i]
		if a.OperStatus != 1 || !a.IsVirtualOrTunnel || !match(a) {
			continue
		}
		if checkNCSI != nil {
			if ok, _ := checkNCSI(a.IfIndex); ok {
				return a.Name, a.IfIndex, true
			}
		}
		if allowFallback && fallback == nil {
			fallback = a
		}
	}
	if fallback != nil {
		return fallback.Name, fallback.IfIndex, false
	}
	return "", 0, false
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
