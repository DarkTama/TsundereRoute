//go:build windows

package sysexec

import (
	"context"
	"testing"

	"golang.org/x/sys/windows"
)

func TestCommandSetsNoWindowFlags(t *testing.T) {
	cmd := Command("netsh", "interface", "ipv4", "show", "interfaces")
	if cmd.SysProcAttr == nil {
		t.Fatal("Command SysProcAttr is nil")
	}
	if !cmd.SysProcAttr.HideWindow {
		t.Error("Command SysProcAttr.HideWindow = false, want true")
	}
	if cmd.SysProcAttr.CreationFlags != windows.CREATE_NO_WINDOW {
		t.Errorf("Command SysProcAttr.CreationFlags = %#x, want %#x", cmd.SysProcAttr.CreationFlags, windows.CREATE_NO_WINDOW)
	}

	ctxCmd := CommandContext(context.Background(), "powershell.exe", "-NoProfile")
	if ctxCmd.SysProcAttr == nil {
		t.Fatal("CommandContext SysProcAttr is nil")
	}
	if !ctxCmd.SysProcAttr.HideWindow {
		t.Error("CommandContext SysProcAttr.HideWindow = false, want true")
	}
	if ctxCmd.SysProcAttr.CreationFlags != windows.CREATE_NO_WINDOW {
		t.Errorf("CommandContext SysProcAttr.CreationFlags = %#x, want %#x", ctxCmd.SysProcAttr.CreationFlags, windows.CREATE_NO_WINDOW)
	}
}
