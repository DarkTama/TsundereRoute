package routing

import (
	"errors"
	"fmt"
	"strings"
)

// ErrAdapterNotFound means the configured name is empty or matches no interface.
var ErrAdapterNotFound = errors.New("interface not found")

// listAdapters is replaced by tests.
var listAdapters = GetAdaptersAddressesNative

// HasPhysicalEthernet reports whether the PC has a non-virtual Ethernet adapter,
// plugged in or not. A failed query counts as yes.
func HasPhysicalEthernet() bool {
	adapters, err := listAdapters()
	if err != nil {
		return true
	}
	for _, a := range adapters {
		if a.IfType == 6 && !a.IsVirtualOrTunnel { // IF_TYPE_ETHERNET_CSMACD
			return true
		}
	}
	return false
}

// ResolveAdapterDetail resolves a configured adapter name to its AdapterDetail
// using exact match first, then non-virtual prefix/substring match, then fallback.
func ResolveAdapterDetail(configuredName string) (*AdapterDetail, error) {
	// An empty name would prefix-match the first adapter.
	target := strings.TrimSpace(configuredName)
	if target == "" {
		return nil, fmt.Errorf("interface matching %q not found: %w", configuredName, ErrAdapterNotFound)
	}

	adapters, err := listAdapters()
	if err != nil {
		return nil, fmt.Errorf("failed to query network adapters: %w", err)
	}

	targetLower := strings.ToLower(target)

	// 1. Exact match (case-insensitive) - always has highest priority
	for i := range adapters {
		if strings.EqualFold(adapters[i].Name, target) {
			return &adapters[i], nil
		}
	}

	// 2. Prefix match among physical / non-virtual adapters
	// This ensures "Ethernet" will NEVER match "Ethernet 2" (TAP) while any real Ethernet exists.
	for i := range adapters {
		if !adapters[i].IsVirtualOrTunnel && strings.HasPrefix(strings.ToLower(adapters[i].Name), targetLower) {
			return &adapters[i], nil
		}
	}

	// 3. Substring match among physical / non-virtual adapters
	for i := range adapters {
		if !adapters[i].IsVirtualOrTunnel && strings.Contains(strings.ToLower(adapters[i].Name), targetLower) {
			return &adapters[i], nil
		}
	}

	// 4. Fallback: prefix match among all adapters (in case user explicitly targets a virtual adapter)
	for i := range adapters {
		if strings.HasPrefix(strings.ToLower(adapters[i].Name), targetLower) {
			return &adapters[i], nil
		}
	}

	// 5. Fallback: substring match among all adapters
	for i := range adapters {
		if strings.Contains(strings.ToLower(adapters[i].Name), targetLower) {
			return &adapters[i], nil
		}
	}

	return nil, fmt.Errorf("interface matching %q not found: %w", configuredName, ErrAdapterNotFound)
}

// ResolveAdapterName returns the friendly name of the resolved adapter.
func ResolveAdapterName(configuredName string) (string, error) {
	detail, err := ResolveAdapterDetail(configuredName)
	if err != nil {
		return configuredName, err
	}
	return detail.Name, nil
}
