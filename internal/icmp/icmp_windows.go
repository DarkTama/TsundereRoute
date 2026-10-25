//go:build windows

package icmp

import (
	"encoding/binary"
	"errors"
	"fmt"
	"net"
	"syscall"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	modIphlpapi         = windows.NewLazySystemDLL("iphlpapi.dll")
	procIcmpCreateFile  = modIphlpapi.NewProc("IcmpCreateFile")
	procIcmpCloseHandle = modIphlpapi.NewProc("IcmpCloseHandle")
	procIcmpSendEcho2Ex = modIphlpapi.NewProc("IcmpSendEcho2Ex")
)

type ipOptionInformation struct {
	Ttl         uint8
	Tos         uint8
	Flags       uint8
	OptionsSize uint8
	OptionsData uintptr
}

type icmpEchoReply struct {
	Address       uint32
	Status        uint32
	RoundTripTime uint32
	DataSize      uint16
	Reserved      uint16
	Data          uintptr
	Options       ipOptionInformation
}

type systemPinger struct{}

// System returns the real OS-backed Pinger.
func System() Pinger { return systemPinger{} }

var payload = []byte("TsundereRoutePing")

func (systemPinger) Echo(src, dst net.IP, ttl int, timeout time.Duration) Result {
	dst4 := dst.To4()
	if dst4 == nil {
		return Result{Status: StatusError, Code: CodeInvalidAddress, Err: fmt.Errorf("invalid IPv4 destination: %v", dst)}
	}
	var srcDW uint32
	if src != nil {
		src4 := src.To4()
		if src4 == nil {
			return Result{Status: StatusError, Code: CodeInvalidAddress, Err: fmt.Errorf("invalid IPv4 source: %v", src)}
		}
		srcDW = binary.LittleEndian.Uint32(src4)
	}
	dstDW := binary.LittleEndian.Uint32(dst4)

	h, _, err := procIcmpCreateFile.Call()
	if h == uintptr(windows.InvalidHandle) || h == 0 {
		return Result{Status: StatusError, Err: fmt.Errorf("IcmpCreateFile failed: %w", err)}
	}
	defer procIcmpCloseHandle.Call(h)

	timeoutMs := uint32(timeout.Milliseconds())
	if timeoutMs == 0 {
		timeoutMs = 1000
	}

	var opts ipOptionInformation
	var optsPtr uintptr
	if ttl > 0 && ttl < 256 {
		opts.Ttl = uint8(ttl)
		optsPtr = uintptr(unsafe.Pointer(&opts))
	}

	replyBuf := make([]byte, 1024)
	start := time.Now()
	ret, _, callErr := procIcmpSendEcho2Ex.Call(
		h, 0, 0, 0,
		uintptr(srcDW),
		uintptr(dstDW),
		uintptr(unsafe.Pointer(&payload[0])),
		uintptr(len(payload)),
		optsPtr,
		uintptr(unsafe.Pointer(&replyBuf[0])),
		uintptr(len(replyBuf)),
		uintptr(timeoutMs),
	)
	elapsed := float64(time.Since(start).Microseconds()) / 1000.0

	if ret == 0 {
		var errno syscall.Errno
		_ = errors.As(callErr, &errno)
		wrapped := fmt.Errorf("ICMP echo failed: %w", callErr)
		switch {
		case errno == CodeReqTimedOut:
			return Result{Status: StatusTimeout, Code: uint32(errno), Err: wrapped}
		case src != nil && (errno == CodeGeneralFailure || errno == CodeWSAEACCES || errno == windows.ERROR_ACCESS_DENIED):
			return Result{Status: StatusBlocked, Code: uint32(errno), Err: wrapped}
		default:
			return Result{Status: StatusError, Code: uint32(errno), Err: wrapped}
		}
	}

	reply := (*icmpEchoReply)(unsafe.Pointer(&replyBuf[0]))
	var a [4]byte
	binary.LittleEndian.PutUint32(a[:], reply.Address)
	res := Result{RTT: elapsed, OSRTT: reply.RoundTripTime, Addr: net.IP(a[:]).To4(), Code: reply.Status}
	switch reply.Status {
	case 0:
		res.Status = StatusOK
	case CodeTTLExpiredTransit:
		res.Status = StatusTTLExpired
	case CodeReqTimedOut:
		res.Status = StatusTimeout
		res.Err = fmt.Errorf("ICMP echo status failure: %d", reply.Status)
	default:
		res.Status = StatusError
		res.Err = fmt.Errorf("ICMP echo status failure: %d", reply.Status)
	}
	return res
}
