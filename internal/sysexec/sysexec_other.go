//go:build !windows

package sysexec

import "os/exec"

func configure(_ *exec.Cmd) {}

func configureGUI(*exec.Cmd) {}
