package sysexec

import (
	"context"
	"os/exec"
)

// Command returns an *exec.Cmd configured to run without creating a visible
// console window on Windows.
func Command(name string, args ...string) *exec.Cmd {
	cmd := exec.Command(name, args...)
	configure(cmd)
	return cmd
}

// CommandContext returns an *exec.Cmd scoped to ctx and configured to run
// without creating a visible console window on Windows.
func CommandContext(ctx context.Context, name string, args ...string) *exec.Cmd {
	cmd := exec.CommandContext(ctx, name, args...)
	configure(cmd)
	return cmd
}

// GUICommand returns an *exec.Cmd for starting a windowed program: it gets no
// console window, but unlike Command its own window is not forced hidden.
func GUICommand(name string, args ...string) *exec.Cmd {
	cmd := exec.Command(name, args...)
	configureGUI(cmd)
	return cmd
}
