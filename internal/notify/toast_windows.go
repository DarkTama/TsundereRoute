//go:build windows

package notify

import (
	"context"
	"fmt"
	"log"
	"os/exec"
	"strings"
	"syscall"
	"time"

	"golang.org/x/sys/windows/registry"
)

const (
	toastPowerShellScript = `
[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] > $null
[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] > $null
$xml = [Console]::In.ReadToEnd()
$doc = New-Object Windows.Data.Xml.Dom.XmlDocument
$doc.LoadXml($xml)
$toast = New-Object Windows.UI.Notifications.ToastNotification $doc
[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('TsundereRoute').Show($toast)
`
)

// WindowsNotifier fires native Windows Toast Notifications via WinRT ToastNotificationManager
type WindowsNotifier struct{}

// NewWindowsNotifier creates a notifier using Windows native toasts
func NewWindowsNotifier() Notifier {
	return &WindowsNotifier{}
}

// NewNotifier creates the default notifier for Windows
func NewNotifier() Notifier {
	return NewWindowsNotifier()
}

// Notify creates and shows a native Windows toast notification asynchronously
func (w *WindowsNotifier) Notify(n Notification) error {
	xmlStr := BuildToastXML(n)

	// Launch PowerShell in goroutine to not block failover engine probe loop
	go func(xmlPayload string) {
		ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
		defer cancel()

		cmd := exec.CommandContext(ctx, "powershell.exe",
			"-NoProfile",
			"-NonInteractive",
			"-ExecutionPolicy", "Bypass",
			"-Command", toastPowerShellScript,
		)
		cmd.Stdin = strings.NewReader(xmlPayload)
		cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true}

		out, err := cmd.CombinedOutput()
		if err != nil {
			log.Printf("[NOTIFY-ERROR] Failed to show Windows Toast: %v (output: %s)", err, strings.TrimSpace(string(out)))
		}
	}(xmlStr)

	return nil
}

// RegisterProtocol registers the 'tsundereroute://' protocol handler in HKCU
func RegisterProtocol(exePath string) error {
	if exePath == "" {
		return fmt.Errorf("exePath cannot be empty")
	}

	// HKCU\Software\Classes\tsundereroute
	key, _, err := registry.CreateKey(registry.CURRENT_USER, `Software\Classes\tsundereroute`, registry.ALL_ACCESS)
	if err != nil {
		return fmt.Errorf("failed to create protocol registry key: %w", err)
	}
	defer key.Close()

	if err := key.SetStringValue("", "URL:TsundereRoute Protocol"); err != nil {
		return fmt.Errorf("failed to set protocol description: %w", err)
	}
	if err := key.SetStringValue("URL Protocol", ""); err != nil {
		return fmt.Errorf("failed to set URL Protocol value: %w", err)
	}

	// HKCU\Software\Classes\tsundereroute\shell\open\command
	cmdKey, _, err := registry.CreateKey(registry.CURRENT_USER, `Software\Classes\tsundereroute\shell\open\command`, registry.ALL_ACCESS)
	if err != nil {
		return fmt.Errorf("failed to create shell command registry key: %w", err)
	}
	defer cmdKey.Close()

	cmdVal := fmt.Sprintf("\"%s\" -action \"%%1\"", exePath)
	if err := cmdKey.SetStringValue("", cmdVal); err != nil {
		return fmt.Errorf("failed to set open command value: %w", err)
	}

	return nil
}

func isProtocolRegisteredIn(root registry.Key) bool {
	key, err := registry.OpenKey(root, `Software\Classes\tsundereroute\shell\open\command`, registry.QUERY_VALUE)
	if err != nil {
		return false
	}
	defer key.Close()

	val, _, err := key.GetStringValue("")
	return err == nil && val != ""
}

// IsProtocolRegistered checks whether 'tsundereroute://' protocol is registered in HKLM or HKCU.
func IsProtocolRegistered() bool {
	return isProtocolRegisteredIn(registry.LOCAL_MACHINE) || isProtocolRegisteredIn(registry.CURRENT_USER)
}
