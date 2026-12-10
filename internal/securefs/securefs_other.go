//go:build !windows

package securefs

import "os"

// SecureFile is a no-op outside Windows.
func SecureFile(string) error { return nil }

// SecureDir only creates the directory outside Windows.
func SecureDir(dir string) error { return os.MkdirAll(dir, 0o755) }
