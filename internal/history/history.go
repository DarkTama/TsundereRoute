package history

import (
	"encoding/json"
	"errors"
	"log"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"sync"
	"time"

	"github.com/DarkTama/TsundereRoute/internal/probe"
)

const (
	// FileName is the JSON file name used to persist daily outage history.
	FileName = "outage-history.json"

	// RetentionDays is the maximum number of calendar days retained on disk and in memory.
	RetentionDays = 30

	// MinSaveInterval is the minimum time between periodic disk writes.
	MinSaveInterval = time.Minute
)

// LinkStats holds the daily outage counters for a single link.
type LinkStats struct {
	Failovers   int   `json:"failovers"`
	DowntimeSec int64 `json:"downtime_sec"`
	RTOCount    int   `json:"rto_count"`
}

// DayEntry is the API representation of one calendar day's outage history.
type DayEntry struct {
	Date  string        `json:"date"`
	Links []LinkSummary `json:"links"`
}

// LinkSummary is the API representation of a single link's counters on a given day.
type LinkSummary struct {
	Name        string `json:"name"`
	Role        string `json:"role,omitempty"`
	Failovers   int    `json:"failovers"`
	DowntimeSec int64  `json:"downtime_sec"`
	RTOCount    int    `json:"rto_count"`
}

type persistedFile struct {
	Version int                             `json:"version"`
	Days    map[string]map[string]LinkStats `json:"days"`
}

type openInterval struct {
	start time.Time
}

// Tracker records per-day, per-link failovers, downtime, and probe loss (RTO) counts.
type Tracker struct {
	mu       sync.Mutex
	filePath string
	secure   []func(string) error
	nowFn    func() time.Time

	days         map[string]map[string]*LinkStats
	downtimeRem  map[string]map[string]time.Duration // sub-second remainder per day/link
	openDown     map[string]openInterval
	lastState    map[string]probe.ProbeState
	dirty        bool
	lastSaveTime time.Time
}

// Option configures a Tracker.
type Option func(*Tracker)

// WithSecureCallbacks sets file-permission callbacks (such as securefs.SecureFile)
// applied to the temp file before renaming it into place.
func WithSecureCallbacks(fns ...func(string) error) Option {
	return func(t *Tracker) {
		for _, fn := range fns {
			if fn != nil {
				t.secure = append(t.secure, fn)
			}
		}
	}
}

// WithNowFunc overrides the clock (for deterministic testing).
func WithNowFunc(fn func() time.Time) Option {
	return func(t *Tracker) {
		if fn != nil {
			t.nowFn = fn
		}
	}
}

// NewTracker creates a Tracker that loads existing history from dir/outage-history.json
// (if dir is non-empty). Missing or corrupt files are ignored and start empty.
func NewTracker(dir string, opts ...Option) *Tracker {
	t := &Tracker{
		nowFn:       time.Now,
		days:        make(map[string]map[string]*LinkStats),
		downtimeRem: make(map[string]map[string]time.Duration),
		openDown:    make(map[string]openInterval),
		lastState:   make(map[string]probe.ProbeState),
	}
	if dir != "" {
		t.filePath = filepath.Join(dir, FileName)
	}
	for _, opt := range opts {
		if opt != nil {
			opt(t)
		}
	}
	t.load()
	return t
}

func (t *Tracker) now() time.Time {
	return t.nowFn().In(time.Local)
}

func isDownState(s probe.ProbeState) bool {
	return s == probe.StateDown || s == probe.StateDisconnected
}

func isUpState(s probe.ProbeState) bool {
	return s == probe.StateHealthy || s == probe.StateDegraded
}

// ObserveLink records a probe cycle observation for a configured link.
// Empty link names are skipped.
func (t *Tracker) ObserveLink(linkName string, state probe.ProbeState, probeFailed bool) {
	linkName = strings.TrimSpace(linkName)
	if linkName == "" {
		return
	}

	t.mu.Lock()
	defer t.mu.Unlock()

	now := t.now()
	t.advanceOpenIntervalsLocked(now)

	prevState := t.lastState[linkName]
	t.lastState[linkName] = state

	if isDownState(state) {
		if _, open := t.openDown[linkName]; !open {
			t.openDown[linkName] = openInterval{start: now}
			t.dirty = true
		}
	} else if isUpState(state) || (isDownState(prevState) && state == probe.StateUnknown) {
		if _, open := t.openDown[linkName]; open {
			delete(t.openDown, linkName)
			t.dirty = true
		}
	}

	if probeFailed {
		dayKey := now.Format("2006-01-02")
		st := t.getOrCreateLinkLocked(dayKey, linkName)
		st.RTOCount++
		t.dirty = true
	}

	t.pruneLocked(now)
	t.maybeSaveLocked(now)
}

// RecordFailover increments the failover count for the given link on the current local calendar day.
// Empty link names are skipped.
func (t *Tracker) RecordFailover(linkName string) {
	linkName = strings.TrimSpace(linkName)
	if linkName == "" {
		return
	}

	t.mu.Lock()
	defer t.mu.Unlock()

	now := t.now()
	t.advanceOpenIntervalsLocked(now)
	dayKey := now.Format("2006-01-02")
	st := t.getOrCreateLinkLocked(dayKey, linkName)
	st.Failovers++
	t.dirty = true

	t.pruneLocked(now)
	t.maybeSaveLocked(now)
}

// Close flushes all open downtime intervals up to now, prunes old days, and persists to disk.
func (t *Tracker) Close() {
	t.mu.Lock()
	defer t.mu.Unlock()

	now := t.now()
	t.advanceOpenIntervalsLocked(now)
	for k := range t.openDown {
		delete(t.openDown, k)
		t.dirty = true
	}
	t.pruneLocked(now)
	if t.dirty {
		t.saveLocked(now)
	}
}

// Snapshot returns the last `days` calendar days (newest first), including any currently open
// downtime intervals up to now without mutating persisted state.
func (t *Tracker) Snapshot(days int, primaryName, secondaryName string) []DayEntry {
	if days < 1 {
		days = 1
	}
	if days > RetentionDays {
		days = RetentionDays
	}

	t.mu.Lock()
	defer t.mu.Unlock()

	now := t.now()
	today := localMidnight(now)

	// Compute live open-interval additions without mutating t.days.
	liveAdd := make(map[string]map[string]time.Duration)
	for linkName, iv := range t.openDown {
		if now.After(iv.start) {
			splitInterval(iv.start, now, func(dayKey string, dur time.Duration) {
				if liveAdd[dayKey] == nil {
					liveAdd[dayKey] = make(map[string]time.Duration)
				}
				liveAdd[dayKey][linkName] += dur
			})
		}
	}

	primaryName = strings.TrimSpace(primaryName)
	secondaryName = strings.TrimSpace(secondaryName)

	result := make([]DayEntry, 0, days)
	for i := 0; i < days; i++ {
		d := today.AddDate(0, 0, -i)
		dayKey := d.Format("2006-01-02")

		recorded := t.days[dayKey]
		liveDay := liveAdd[dayKey]
		remDay := t.downtimeRem[dayKey]

		seen := make(map[string]bool)
		links := make([]LinkSummary, 0, 2)

		addStats := func(name, role string) {
			var ls LinkStats
			if recorded != nil && recorded[name] != nil {
				ls = *recorded[name]
			}
			var totalDur time.Duration
			if remDay != nil {
				totalDur += remDay[name]
			}
			if liveDay != nil {
				totalDur += liveDay[name]
			}
			ls.DowntimeSec += int64(totalDur / time.Second)
			links = append(links, LinkSummary{
				Name:        name,
				Role:        role,
				Failovers:   ls.Failovers,
				DowntimeSec: ls.DowntimeSec,
				RTOCount:    ls.RTOCount,
			})
		}

		addConfigured := func(name, role string) {
			if name == "" || seen[name] {
				return
			}
			seen[name] = true
			addStats(name, role)
		}

		addConfigured(primaryName, "primary")
		addConfigured(secondaryName, "secondary")

		// Include any other recorded links for this day (e.g. if adapter was changed earlier today).
		var extraNames []string
		for name := range recorded {
			if !seen[name] {
				extraNames = append(extraNames, name)
				seen[name] = true
			}
		}
		for name := range liveDay {
			if !seen[name] {
				extraNames = append(extraNames, name)
				seen[name] = true
			}
		}
		sort.Strings(extraNames)
		for _, name := range extraNames {
			addStats(name, "")
		}

		result = append(result, DayEntry{
			Date:  dayKey,
			Links: links,
		})
	}

	return result
}

func (t *Tracker) getOrCreateLinkLocked(dayKey, linkName string) *LinkStats {
	dayMap := t.days[dayKey]
	if dayMap == nil {
		dayMap = make(map[string]*LinkStats)
		t.days[dayKey] = dayMap
	}
	st := dayMap[linkName]
	if st == nil {
		st = &LinkStats{}
		dayMap[linkName] = st
	}
	return st
}

func (t *Tracker) advanceOpenIntervalsLocked(now time.Time) {
	for linkName, iv := range t.openDown {
		if now.After(iv.start) {
			splitInterval(iv.start, now, func(dayKey string, dur time.Duration) {
				if dur <= 0 {
					return
				}
				if t.downtimeRem[dayKey] == nil {
					t.downtimeRem[dayKey] = make(map[string]time.Duration)
				}
				total := t.downtimeRem[dayKey][linkName] + dur
				sec := int64(total / time.Second)
				t.downtimeRem[dayKey][linkName] = total - time.Duration(sec)*time.Second
				if sec > 0 {
					st := t.getOrCreateLinkLocked(dayKey, linkName)
					st.DowntimeSec += sec
					t.dirty = true
				}
			})
			t.openDown[linkName] = openInterval{start: now}
		}
	}
}

func splitInterval(start, end time.Time, emit func(dayKey string, dur time.Duration)) {
	if !end.After(start) {
		return
	}
	cur := start.In(time.Local)
	endLocal := end.In(time.Local)
	for cur.Before(endLocal) {
		nextMidnight := localMidnight(cur).AddDate(0, 0, 1)
		segEnd := endLocal
		if nextMidnight.Before(segEnd) {
			segEnd = nextMidnight
		}
		dur := segEnd.Sub(cur)
		if dur > 0 {
			emit(cur.Format("2006-01-02"), dur)
		}
		cur = segEnd
	}
}

func localMidnight(t time.Time) time.Time {
	lt := t.In(time.Local)
	return time.Date(lt.Year(), lt.Month(), lt.Day(), 0, 0, 0, 0, lt.Location())
}

func (t *Tracker) pruneLocked(now time.Time) {
	cutoff := localMidnight(now).AddDate(0, 0, -(RetentionDays - 1)).Format("2006-01-02")
	for dayKey := range t.days {
		if dayKey < cutoff {
			delete(t.days, dayKey)
			t.dirty = true
		}
	}
	for dayKey := range t.downtimeRem {
		if dayKey < cutoff {
			delete(t.downtimeRem, dayKey)
		}
	}
}

func (t *Tracker) maybeSaveLocked(now time.Time) {
	if !t.dirty || t.filePath == "" {
		return
	}
	if !t.lastSaveTime.IsZero() && now.Sub(t.lastSaveTime) < MinSaveInterval {
		return
	}
	t.saveLocked(now)
}

func (t *Tracker) saveLocked(now time.Time) {
	if t.filePath == "" {
		t.dirty = false
		return
	}
	dir := filepath.Dir(t.filePath)
	if err := os.MkdirAll(dir, 0o755); err != nil {
		log.Printf("⚠️  Could not create history dir %s: %v", dir, err)
		return
	}

	out := persistedFile{
		Version: 1,
		Days:    make(map[string]map[string]LinkStats, len(t.days)),
	}
	for dayKey, links := range t.days {
		dayOut := make(map[string]LinkStats, len(links))
		for name, st := range links {
			if st != nil {
				dayOut[name] = *st
			}
		}
		if len(dayOut) > 0 {
			out.Days[dayKey] = dayOut
		}
	}

	data, err := json.MarshalIndent(out, "", "  ")
	if err != nil {
		log.Printf("⚠️  Could not marshal outage history: %v", err)
		return
	}
	data = append(data, '\n')

	tmp, err := os.CreateTemp(dir, "outage-history-*.tmp")
	if err != nil {
		log.Printf("⚠️  Could not create temp history file: %v", err)
		return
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
		log.Printf("⚠️  Could not write temp history file: %v", err)
		return
	}
	if err := tmp.Sync(); err != nil {
		_ = tmp.Close()
		log.Printf("⚠️  Could not sync temp history file: %v", err)
		return
	}
	if err := tmp.Close(); err != nil {
		log.Printf("⚠️  Could not close temp history file: %v", err)
		return
	}

	for _, fn := range t.secure {
		if err := fn(tmpPath); err != nil {
			log.Printf("⚠️  Could not secure temp history file: %v", err)
			return
		}
	}

	if err := os.Rename(tmpPath, t.filePath); err != nil {
		log.Printf("⚠️  Could not rename history file: %v", err)
		return
	}
	cleanup = false
	t.dirty = false
	t.lastSaveTime = now
}

func (t *Tracker) load() {
	if t.filePath == "" {
		return
	}
	data, err := os.ReadFile(t.filePath)
	if err != nil {
		if !errors.Is(err, os.ErrNotExist) {
			log.Printf("⚠️  Could not read outage history %s: %v", t.filePath, err)
		}
		return
	}
	var pf persistedFile
	if err := json.Unmarshal(data, &pf); err != nil {
		log.Printf("⚠️  Corrupt outage history %s, starting empty: %v", t.filePath, err)
		return
	}
	for dayKey, links := range pf.Days {
		if len(dayKey) != len("2006-01-02") {
			continue
		}
		if _, err := time.Parse("2006-01-02", dayKey); err != nil {
			continue
		}
		for name, st := range links {
			name = strings.TrimSpace(name)
			if name == "" {
				continue
			}
			dst := t.getOrCreateLinkLocked(dayKey, name)
			*dst = st
		}
	}
	t.pruneLocked(t.now())
}
