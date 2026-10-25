//go:build !windows

package probe

func checkNCSIForInterfaceNative(ifIndex uint32) (bool, error) {
	return true, nil
}
