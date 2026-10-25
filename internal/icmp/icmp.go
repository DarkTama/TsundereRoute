// Package icmp is a small, reusable wrapper around the OS ICMP echo facility.
//
// On Windows it uses IcmpSendEcho2Ex from iphlpapi.dll, which works without
// administrator privileges. A source IPv4 address may be supplied to pin the
// echo to one adapter (nil means "let the OS routing table decide"), and a TTL
// may be supplied (0 means OS default) which is what a traceroute needs.
package icmp

import (
	"net"
	"time"
)

// Status classifies the outcome of a single echo request.
type Status int

const (
	// StatusOK means an echo reply was received.
	StatusOK Status = iota
	// StatusTimeout means nothing came back within the timeout.
	StatusTimeout
	// StatusTTLExpired means an intermediate hop answered "TTL exceeded"
	// (Result.Addr is that hop). This is the success case for traceroute.
	StatusTTLExpired
	// StatusBlocked means the OS refused to send from the requested source
	// address (e.g. a VPN/WARP filter blocks sockets bound to the physical
	// adapter). It is deliberately distinct from a timeout.
	StatusBlocked
	// StatusError is any other failure; see Result.Code / Result.Err.
	StatusError
)

func (s Status) String() string {
	switch s {
	case StatusOK:
		return "ok"
	case StatusTimeout:
		return "timeout"
	case StatusTTLExpired:
		return "ttl_expired"
	case StatusBlocked:
		return "blocked"
	default:
		return "error"
	}
}

// Windows IP_STATUS / error values we care about.
const (
	CodeTTLExpiredTransit = 11013
	CodeReqTimedOut       = 11010
	CodeGeneralFailure    = 11050
	CodeWSAEACCES         = 10013
	// CodeInvalidAddress is a local (non-OS) code for bad input addresses.
	CodeInvalidAddress = 1
)

// Result is the outcome of one echo.
type Result struct {
	Status Status
	// RTT is the measured round trip time in milliseconds (sub-millisecond
	// precision, measured around the OS call). Only meaningful for OK/TTLExpired.
	RTT float64
	// OSRTT is the whole-millisecond RTT reported by the OS.
	OSRTT uint32
	// Addr is the address that answered (the target, or a hop for TTLExpired).
	Addr net.IP
	// Code is the OS status/error code for non-OK results.
	Code uint32
	// Err describes a failure; nil for StatusOK and StatusTTLExpired.
	Err error
}

// Pinger sends one ICMP echo request.
//
// src may be nil (OS routing). ttl 0 means the OS default. Implementations
// must be safe for concurrent use.
type Pinger interface {
	Echo(src, dst net.IP, ttl int, timeout time.Duration) Result
}

// PingerFunc adapts a function to the Pinger interface (handy for tests).
type PingerFunc func(src, dst net.IP, ttl int, timeout time.Duration) Result

// Echo implements Pinger.
func (f PingerFunc) Echo(src, dst net.IP, ttl int, timeout time.Duration) Result {
	return f(src, dst, ttl, timeout)
}
