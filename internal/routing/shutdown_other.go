//go:build !windows

package routing

func RegisterShutdownHook(fn func()) {}
