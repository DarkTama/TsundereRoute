//go:build !windows

package wifi

import "errors"

func queryCurrentSignalNative(iface string) (SignalInfo, error) {
	return SignalInfo{}, nil
}

func scanVisibleNetworksNative(iface string, triggerScan bool) ([]VisibleNetwork, error) {
	return nil, errors.New("wifi scanning is only supported on Windows")
}
