//go:build windows

package winsvc

import (
	"errors"
	"fmt"
	"log"
	"syscall"
	"time"

	"golang.org/x/sys/windows"
	"golang.org/x/sys/windows/svc"
	"golang.org/x/sys/windows/svc/mgr"
)

const (
	description  = "Automatic network failover between the primary and secondary connection."
	stateTimeout = 30 * time.Second
)

// IsService reports whether the process was started by the service manager.
func IsService() (bool, error) { return svc.IsWindowsService() }

// Run hands the process to the service manager and blocks until the service
// stops. start builds the backend.
func Run(start func() (App, error)) error {
	return svc.Run(Name, &handler{start: start})
}

type handler struct{ start func() (App, error) }

// Execute implements svc.Handler.
func (h *handler) Execute(_ []string, requests <-chan svc.ChangeRequest, status chan<- svc.Status) (bool, uint32) {
	status <- svc.Status{State: svc.StartPending, WaitHint: uint32(stateTimeout.Milliseconds())}
	app, err := h.start()
	if err != nil {
		log.Printf("❌ Service start failed: %v", err)
		return true, 1
	}
	status <- svc.Status{State: svc.Running, Accepts: svc.AcceptStop | svc.AcceptShutdown | svc.AcceptSessionChange}

	stop := func() {
		status <- svc.Status{State: svc.StopPending, WaitHint: uint32(stateTimeout.Milliseconds())}
		app.Stop()
	}
	for {
		select {
		case err := <-app.Done():
			log.Printf("❌ Service stopping after a fatal error: %v", err)
			stop()
			return true, 2
		case req := <-requests:
			switch req.Cmd {
			case svc.Interrogate:
				status <- req.CurrentStatus
			case svc.SessionChange:
				if ShouldReload(req.EventType) {
					go app.SessionChanged()
				}
			case svc.Stop, svc.Shutdown:
				stop()
				return false, 0
			}
		}
	}
}

func connect() (*mgr.Mgr, error) {
	m, err := mgr.Connect()
	if err != nil {
		return nil, fmt.Errorf("connect to the service manager (run as administrator): %w", err)
	}
	return m, nil
}

func withService(fn func(s *mgr.Service) error) error {
	m, err := connect()
	if err != nil {
		return err
	}
	defer m.Disconnect()
	s, err := m.OpenService(Name)
	if err != nil {
		return fmt.Errorf("open service: %w", err)
	}
	defer s.Close()
	return fn(s)
}

// Install registers exe as an automatic LocalSystem service, or updates the
// existing registration.
func Install(exe string) error {
	m, err := connect()
	if err != nil {
		return err
	}
	defer m.Disconnect()

	s, err := m.OpenService(Name)
	switch {
	case err == nil:
		defer s.Close()
		c, err := s.Config()
		if err != nil {
			return fmt.Errorf("read service config: %w", err)
		}
		c.BinaryPathName = syscall.EscapeArg(exe)
		c.StartType = mgr.StartAutomatic
		c.DisplayName = Name
		c.Description = description
		c.ServiceStartName = "LocalSystem"
		if err := s.UpdateConfig(c); err != nil {
			return fmt.Errorf("update service: %w", err)
		}
	case errors.Is(err, windows.ERROR_SERVICE_DOES_NOT_EXIST):
		s, err = m.CreateService(Name, exe, mgr.Config{
			DisplayName: Name,
			Description: description,
			StartType:   mgr.StartAutomatic,
		})
		if err != nil {
			return fmt.Errorf("create service: %w", err)
		}
		defer s.Close()
	default:
		return fmt.Errorf("open service: %w", err)
	}

	restart := mgr.RecoveryAction{Type: mgr.ServiceRestart, Delay: 5 * time.Second}
	if err := s.SetRecoveryActions([]mgr.RecoveryAction{restart, restart, restart}, 24*60*60); err != nil {
		return fmt.Errorf("set recovery actions: %w", err)
	}
	if err := s.SetRecoveryActionsOnNonCrashFailures(true); err != nil {
		return fmt.Errorf("set recovery flag: %w", err)
	}
	return nil
}

// Uninstall stops and deletes the service. A missing service is not an error.
func Uninstall() error {
	if err := Stop(); err != nil && !errors.Is(err, windows.ERROR_SERVICE_DOES_NOT_EXIST) {
		log.Printf("⚠️  Stop before delete: %v", err)
	}
	err := withService(func(s *mgr.Service) error { return s.Delete() })
	if errors.Is(err, windows.ERROR_SERVICE_DOES_NOT_EXIST) {
		return nil
	}
	return err
}

// Start starts the installed service and waits until it runs.
func Start() error {
	return withService(func(s *mgr.Service) error {
		if err := s.Start(); err != nil && !errors.Is(err, windows.ERROR_SERVICE_ALREADY_RUNNING) {
			return fmt.Errorf("start service: %w", err)
		}
		return waitState(s, svc.Running)
	})
}

// Stop stops the service and waits until it has stopped.
func Stop() error {
	return withService(func(s *mgr.Service) error {
		if _, err := s.Control(svc.Stop); err != nil && !errors.Is(err, windows.ERROR_SERVICE_NOT_ACTIVE) {
			return fmt.Errorf("stop service: %w", err)
		}
		return waitState(s, svc.Stopped)
	})
}

func waitState(s *mgr.Service, want svc.State) error {
	deadline := time.Now().Add(stateTimeout)
	for {
		st, err := s.Query()
		if err != nil {
			return fmt.Errorf("query service: %w", err)
		}
		if st.State == want {
			return nil
		}
		if want == svc.Running && st.State == svc.Stopped {
			return errors.New(`service stopped during startup (see the log under %ProgramData%\TsundereRoute\logs)`)
		}
		if time.Now().After(deadline) {
			return fmt.Errorf("service did not reach state %d within %s", want, stateTimeout)
		}
		time.Sleep(200 * time.Millisecond)
	}
}
