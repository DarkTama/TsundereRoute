package pingmon

import (
	"encoding/csv"
	"fmt"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/config"
)

// LogHeader is the CSV header shared by the log files and the in-memory export.
var LogHeader = []string{"timestamp_rfc3339", "target", "ip", "source", "status", "rtt_ms", "wifi_signal_percent", "vpn"}

const (
	logFilePrefix = "pingtracer-"
	logFileSuffix = ".csv"
	logDateLayout = "2006-01-02"
)

// LogEntry is one line of the CSV log.
type LogEntry struct {
	T             time.Time
	Target        string
	IP            string
	Source        string
	Status        SampleStatus
	RTT           float32
	WifiSignal    uint8
	HasWifiSignal bool
	VPN           string
}

func (e LogEntry) record() []string {
	rtt := ""
	if e.Status == StatusOK {
		rtt = strconv.FormatFloat(float64(e.RTT), 'f', 2, 32)
	}
	wifiSig := ""
	if e.HasWifiSignal {
		wifiSig = strconv.Itoa(int(e.WifiSignal))
	}
	return []string{e.T.Format(time.RFC3339Nano), e.Target, e.IP, e.Source, e.Status.String(), rtt, wifiSig, e.VPN}
}

// LogOptions configures a LogWriter.
type LogOptions struct {
	Dir           string
	Mode          string
	RetentionDays int
	MaxBytes      int64
	FlushEvery    time.Duration    // default 2s
	Now           func() time.Time // default time.Now (fake clock in tests)
	QueueSize     int              // default 8192
}

// LogWriter writes ping results to one CSV file per day. Log() never touches
// the disk: entries are queued and written by a single background goroutine.
type LogWriter struct {
	dir       string
	requested string // configured dir as requested (before fallback)
	opts      LogOptions
	mode      atomic.Value // string
	retDays   atomic.Int64
	maxBytes  atomic.Int64
	dropped   atomic.Uint64

	ch     chan LogEntry
	done   chan struct{}
	closed atomic.Bool
	wg     sync.WaitGroup

	// owned by the writer goroutine (or tests via the sync helpers, under mu)
	mu       sync.Mutex
	file     *os.File
	csvw     *csv.Writer
	curDate  string
	lastErr  atomic.Value // string
	lastHous time.Time
}

// DefaultLogDir returns %ProgramData%\TsundereRoute\logs.
func DefaultLogDir() string {
	pd := os.Getenv("ProgramData")
	if pd == "" {
		pd = os.TempDir()
	}
	return filepath.Join(pd, "TsundereRoute", "logs")
}

func fallbackLogDir() string {
	if exe, err := os.Executable(); err == nil {
		return filepath.Join(filepath.Dir(exe), "logs")
	}
	return "logs"
}

func dirWritable(dir string) bool {
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return false
	}
	f, err := os.CreateTemp(dir, ".wtest-*")
	if err != nil {
		return false
	}
	name := f.Name()
	_ = f.Close()
	_ = os.Remove(name)
	return true
}

// ResolveLogDir picks the configured directory (or the default), falling back
// to a "logs" folder next to the executable if it is not writable.
func ResolveLogDir(configured string) string {
	dir := strings.TrimSpace(configured)
	if dir == "" {
		dir = DefaultLogDir()
	}
	if dirWritable(dir) {
		return dir
	}
	return fallbackLogDir()
}

// NewLogWriter creates the writer and starts its goroutine. The directory is
// resolved (with fallback) immediately.
func NewLogWriter(o LogOptions) *LogWriter {
	if o.FlushEvery <= 0 {
		o.FlushEvery = 2 * time.Second
	}
	if o.Now == nil {
		o.Now = time.Now
	}
	if o.QueueSize <= 0 {
		o.QueueSize = 8192
	}
	lw := &LogWriter{dir: ResolveLogDir(o.Dir), opts: o, ch: make(chan LogEntry, o.QueueSize), done: make(chan struct{})}
	lw.SetMode(o.Mode)
	lw.SetRetention(o.RetentionDays, o.MaxBytes)
	lw.lastErr.Store("")
	lw.mu.Lock()
	lw.enforceRetentionLocked()
	lw.mu.Unlock()
	lw.wg.Add(1)
	go lw.loop()
	return lw
}

// Dir returns the effective log directory.
func (lw *LogWriter) Dir() string { return lw.dir }

// Mode returns the current log mode.
func (lw *LogWriter) Mode() string { return lw.mode.Load().(string) }

// SetMode changes the mode at runtime (off | failures | all).
func (lw *LogWriter) SetMode(m string) {
	switch m {
	case config.LogOff, config.LogFailures, config.LogAll:
	default:
		m = config.LogFailures
	}
	lw.mode.Store(m)
}

// SetRetention updates retention days and the total size cap in bytes.
func (lw *LogWriter) SetRetention(days int, maxBytes int64) {
	lw.retDays.Store(int64(days))
	lw.maxBytes.Store(maxBytes)
}

// Dropped returns the number of entries dropped because the queue was full.
func (lw *LogWriter) Dropped() uint64 { return lw.dropped.Load() }

// LastError returns the most recent I/O error text ("" if none).
func (lw *LogWriter) LastError() string { return lw.lastErr.Load().(string) }

// wants reports whether an entry passes the mode filter.
func (lw *LogWriter) wants(st SampleStatus) bool {
	switch lw.Mode() {
	case config.LogAll:
		return true
	case config.LogFailures:
		return st != StatusOK
	}
	return false
}

// Log queues an entry. It never blocks and never does disk I/O.
func (lw *LogWriter) Log(e LogEntry) {
	if lw == nil || lw.closed.Load() || !lw.wants(e.Status) {
		return
	}
	select {
	case lw.ch <- e:
	default:
		lw.dropped.Add(1)
	}
}

func (lw *LogWriter) loop() {
	defer lw.wg.Done()
	tk := time.NewTicker(lw.opts.FlushEvery)
	defer tk.Stop()
	for {
		select {
		case e := <-lw.ch:
			lw.mu.Lock()
			lw.writeLocked(e)
			lw.mu.Unlock()
		case <-tk.C:
			lw.mu.Lock()
			lw.flushLocked()
			lw.maybeRetentionLocked()
			lw.mu.Unlock()
		case <-lw.done:
			for {
				select {
				case e := <-lw.ch:
					lw.mu.Lock()
					lw.writeLocked(e)
					lw.mu.Unlock()
				default:
					lw.mu.Lock()
					lw.flushLocked()
					lw.closeFileLocked()
					lw.mu.Unlock()
					return
				}
			}
		}
	}
}

// Close drains the queue, flushes and closes the file.
func (lw *LogWriter) Close() {
	if lw == nil || !lw.closed.CompareAndSwap(false, true) {
		return
	}
	close(lw.done)
	lw.wg.Wait()
}

func (lw *LogWriter) fileNameFor(day string) string {
	return filepath.Join(lw.dir, logFilePrefix+day+logFileSuffix)
}

func (lw *LogWriter) setErr(err error) {
	if err != nil {
		lw.lastErr.Store(err.Error())
	}
}

func (lw *LogWriter) writeLocked(e LogEntry) {
	day := e.T.Local().Format(logDateLayout)
	if lw.file == nil || day != lw.curDate {
		lw.flushLocked()
		lw.closeFileLocked()
		if err := os.MkdirAll(lw.dir, 0o755); err != nil {
			lw.setErr(err)
			return
		}
		f, err := os.OpenFile(lw.fileNameFor(day), os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o644)
		if err != nil {
			lw.setErr(err)
			return
		}
		lw.file, lw.curDate = f, day
		lw.csvw = csv.NewWriter(f)
		if st, err := f.Stat(); err == nil && st.Size() == 0 {
			_ = lw.csvw.Write(LogHeader)
		}
		lw.enforceRetentionLocked() // new day: prune
	}
	if err := lw.csvw.Write(e.record()); err != nil {
		lw.setErr(err)
	}
}

func (lw *LogWriter) flushLocked() {
	if lw.csvw != nil {
		lw.csvw.Flush()
		if err := lw.csvw.Error(); err != nil {
			lw.setErr(err)
		}
	}
}

func (lw *LogWriter) closeFileLocked() {
	if lw.file != nil {
		_ = lw.file.Close()
		lw.file, lw.csvw, lw.curDate = nil, nil, ""
	}
}

func (lw *LogWriter) maybeRetentionLocked() {
	now := lw.opts.Now()
	if now.Sub(lw.lastHous) >= time.Hour {
		lw.enforceRetentionLocked()
	}
}

type logFile struct {
	path string
	name string
	day  time.Time
	size int64
}

func (lw *LogWriter) listLocked() []logFile {
	ents, err := os.ReadDir(lw.dir)
	if err != nil {
		return nil
	}
	var out []logFile
	for _, e := range ents {
		n := e.Name()
		if e.IsDir() || !strings.HasPrefix(n, logFilePrefix) || !strings.HasSuffix(n, logFileSuffix) {
			continue
		}
		ds := strings.TrimSuffix(strings.TrimPrefix(n, logFilePrefix), logFileSuffix)
		d, err := time.ParseInLocation(logDateLayout, ds, time.Local)
		if err != nil {
			continue
		}
		info, err := e.Info()
		if err != nil {
			continue
		}
		out = append(out, logFile{path: filepath.Join(lw.dir, n), name: n, day: d, size: info.Size()})
	}
	sort.Slice(out, func(i, j int) bool { return out[i].day.Before(out[j].day) })
	return out
}

// enforceRetentionLocked deletes files older than the retention window, then
// the oldest files until the total size is under the cap. The file for the
// current day is never deleted.
func (lw *LogWriter) enforceRetentionLocked() {
	now := lw.opts.Now().Local()
	lw.lastHous = now
	today := now.Format(logDateLayout)
	days := int(lw.retDays.Load())
	files := lw.listLocked()

	if days > 0 {
		cutoff := time.Date(now.Year(), now.Month(), now.Day(), 0, 0, 0, 0, time.Local).AddDate(0, 0, -days)
		kept := files[:0]
		for _, f := range files {
			if f.day.Before(cutoff) && f.day.Format(logDateLayout) != today {
				if err := os.Remove(f.path); err != nil {
					lw.setErr(err)
					kept = append(kept, f)
				}
				continue
			}
			kept = append(kept, f)
		}
		files = kept
	}

	if limit := lw.maxBytes.Load(); limit > 0 {
		var total int64
		for _, f := range files {
			total += f.size
		}
		for _, f := range files { // oldest first
			if total <= limit {
				break
			}
			if f.day.Format(logDateLayout) == today {
				continue
			}
			if err := os.Remove(f.path); err != nil {
				lw.setErr(err)
				continue
			}
			total -= f.size
		}
	}
}

// DebugSummary is used in error messages.
func (lw *LogWriter) String() string { return fmt.Sprintf("LogWriter(%s,%s)", lw.dir, lw.Mode()) }
