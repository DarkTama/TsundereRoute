//go:build windows

package userconfig

import (
	"errors"
	"fmt"
	"runtime"
	"strings"

	"golang.org/x/sys/windows"
	"golang.org/x/sys/windows/registry"
)

var procImpersonateLoggedOnUser = windows.NewLazySystemDLL("advapi32.dll").NewProc("ImpersonateLoggedOnUser")

const noConsoleSession = 0xFFFFFFFF

// ConsoleResolver finds the user of the physical console session. It needs to
// run as LocalSystem.
type ConsoleResolver struct{}

// ActiveUser implements Resolver.
func (ConsoleResolver) ActiveUser() (*User, error) {
	session := windows.WTSGetActiveConsoleSessionId()
	if session == noConsoleSession {
		return nil, ErrNoUser
	}
	var token windows.Token
	if err := windows.WTSQueryUserToken(session, &token); err != nil {
		if errors.Is(err, windows.ERROR_NO_TOKEN) {
			return nil, ErrNoUser
		}
		return nil, fmt.Errorf("WTSQueryUserToken(%d): %w", session, err)
	}
	u, err := userFromToken(token)
	if err != nil {
		_ = token.Close()
		return nil, err
	}
	return u, nil
}

func userFromToken(token windows.Token) (*User, error) {
	tu, err := token.GetTokenUser()
	if err != nil {
		return nil, fmt.Errorf("GetTokenUser: %w", err)
	}
	local, err := token.KnownFolderPath(windows.FOLDERID_LocalAppData, windows.KF_FLAG_DEFAULT)
	if err != nil {
		return nil, fmt.Errorf("resolve LocalAppData: %w", err)
	}
	name, _, _, err := tu.User.Sid.LookupAccount("")
	if err != nil {
		name = ""
	}
	sid := tu.User.Sid.String()
	return &User{
		ID:           sid,
		Name:         name,
		LocalAppData: local,
		Language:     displayLanguage(sid),
		Run:          func(fn func() error) error { return runAs(token, fn) },
		Close:        func() { _ = token.Close() },
	}, nil
}

// runAs executes fn on a locked thread that impersonates token, so that a
// junction or link planted in the user's folder grants no extra rights.
func runAs(token windows.Token, fn func() error) error {
	runtime.LockOSThread()
	if r, _, err := procImpersonateLoggedOnUser.Call(uintptr(token)); r == 0 {
		runtime.UnlockOSThread()
		return fmt.Errorf("ImpersonateLoggedOnUser: %w", err)
	}
	defer func() {
		// A thread that cannot revert stays locked and dies with the goroutine.
		if windows.RevertToSelf() == nil {
			runtime.UnlockOSThread()
		}
	}()
	return fn()
}

// displayLanguage reads the user's Windows display language from their hive.
func displayLanguage(sid string) string {
	for _, c := range []struct{ key, value string }{
		{`\Control Panel\Desktop`, "PreferredUILanguages"},
		{`\Control Panel\Desktop\MuiCached`, "MachinePreferredUILanguages"},
	} {
		k, err := registry.OpenKey(registry.USERS, sid+c.key, registry.QUERY_VALUE)
		if err != nil {
			continue
		}
		langs, _, err := k.GetStringsValue(c.value)
		_ = k.Close()
		if err != nil || len(langs) == 0 {
			continue
		}
		if strings.HasPrefix(strings.ToLower(langs[0]), "id") {
			return "id"
		}
		return "en"
	}
	return ""
}
