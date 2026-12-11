//go:build windows

package wifi

import (
	"testing"
	"unsafe"
)

func TestWlanAvailableNetworkStructLayout(t *testing.T) {
	if got := unsafe.Sizeof(wlanAvailableNetwork{}); got != 628 {
		t.Fatalf("sizeof(wlanAvailableNetwork) = %d, want 628", got)
	}
	if got := unsafe.Offsetof(wlanAvailableNetwork{}.WlanSignalQuality); got != 604 {
		t.Fatalf("offsetof(WlanSignalQuality) = %d, want 604", got)
	}
	if got := unsafe.Offsetof(wlanAvailableNetwork{}.Flags); got != 620 {
		t.Fatalf("offsetof(Flags) = %d, want 620", got)
	}
}

func TestParseWlanAvailableNetworkList(t *testing.T) {
	// Allocate contiguous memory for wlanAvailableNetworkList with 3 items.
	headerSize := unsafe.Offsetof(wlanAvailableNetworkList{}.Network)
	itemSize := unsafe.Sizeof(wlanAvailableNetwork{})
	buf := make([]byte, headerSize+3*itemSize)

	list := (*wlanAvailableNetworkList)(unsafe.Pointer(&buf[0]))
	list.NumberOfItems = 3

	items := unsafe.Slice(&list.Network[0], 3)

	// Item 0: hidden empty SSID (should be skipped)
	items[0].Dot11Ssid.SSIDLength = 0
	items[0].WlanSignalQuality = 95

	// Item 1: Office_5G weak entry without profile flag
	copy(items[1].Dot11Ssid.SSID[:], "Office_5G")
	items[1].Dot11Ssid.SSIDLength = uint32(len("Office_5G"))
	items[1].WlanSignalQuality = 42

	// Item 2: Office_5G stronger entry with profile + connected flags
	copy(items[2].Dot11Ssid.SSID[:], "Office_5G")
	items[2].Dot11Ssid.SSIDLength = uint32(len("Office_5G"))
	items[2].WlanSignalQuality = 88
	items[2].Flags = wlanAvailableNetworkHasProfile | wlanAvailableNetworkConnected

	got := parseWlanAvailableNetworkList(list)
	if len(got) != 1 {
		t.Fatalf("expected 1 deduped network, got %d: %+v", len(got), got)
	}
	if got[0].SSID != "Office_5G" || got[0].SignalPercent != 88 || !got[0].HasProfile || !got[0].Connected {
		t.Fatalf("unexpected parsed network: %+v", got[0])
	}
}
