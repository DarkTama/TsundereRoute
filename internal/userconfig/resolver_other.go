//go:build !windows

package userconfig

// ConsoleResolver finds the user of the console session (Windows only).
type ConsoleResolver struct{}

// ActiveUser implements Resolver.
func (ConsoleResolver) ActiveUser() (*User, error) { return nil, ErrNoUser }
