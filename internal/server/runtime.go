package server

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
)

const runtimeFileName = "runtime.json"

// RuntimeInfo describes the running backend instance for local UI discovery.
type RuntimeInfo struct {
	BaseURL string `json:"base_url"`
	Token   string `json:"token"`
	PID     int    `json:"pid"`
	Version string `json:"version"`
}

// WriteRuntimeFile atomically writes runtime.json into dir using a temp file and rename.
// The optional secure callbacks set the file's permissions before it becomes
// visible under its final name.
func WriteRuntimeFile(dir string, info RuntimeInfo, secure ...func(path string) error) error {
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return fmt.Errorf("create runtime dir: %w", err)
	}

	data, err := json.MarshalIndent(info, "", "  ")
	if err != nil {
		return fmt.Errorf("marshal runtime info: %w", err)
	}
	data = append(data, '\n')

	tmp, err := os.CreateTemp(dir, "runtime-*.tmp")
	if err != nil {
		return fmt.Errorf("create temp runtime file: %w", err)
	}
	tmpPath := tmp.Name()
	cleanup := true
	defer func() {
		if cleanup {
			_ = os.Remove(tmpPath)
		}
	}()

	if _, err := tmp.Write(data); err != nil {
		_ = tmp.Close()
		return fmt.Errorf("write temp runtime file: %w", err)
	}
	if err := tmp.Sync(); err != nil {
		_ = tmp.Close()
		return fmt.Errorf("sync temp runtime file: %w", err)
	}
	if err := tmp.Close(); err != nil {
		return fmt.Errorf("close temp runtime file: %w", err)
	}

	for _, fn := range secure {
		if err := fn(tmpPath); err != nil {
			return fmt.Errorf("secure runtime file: %w", err)
		}
	}

	targetPath := filepath.Join(dir, runtimeFileName)
	if err := os.Rename(tmpPath, targetPath); err != nil {
		return fmt.Errorf("rename runtime file: %w", err)
	}
	cleanup = false
	return nil
}

// ReadRuntimeFile reads and decodes runtime.json from dir.
func ReadRuntimeFile(dir string) (RuntimeInfo, error) {
	data, err := os.ReadFile(filepath.Join(dir, runtimeFileName))
	if err != nil {
		return RuntimeInfo{}, err
	}
	var info RuntimeInfo
	if err := json.Unmarshal(data, &info); err != nil {
		return RuntimeInfo{}, err
	}
	return info, nil
}

// RemoveRuntimeFile removes runtime.json from dir if present.
func RemoveRuntimeFile(dir string) {
	_ = os.Remove(filepath.Join(dir, runtimeFileName))
}
