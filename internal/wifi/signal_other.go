//go:build !windows

package wifi

func queryCurrentSignalNative(iface string) (SignalInfo, error) {
	return SignalInfo{}, nil
}
