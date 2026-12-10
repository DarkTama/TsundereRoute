// Package i18n holds the small set of user-facing strings produced by the Go
// side (tray menu, Windows notifications). The native UI has its own dictionary.
package i18n

import (
	"fmt"
	"sync/atomic"
)

var systemLang atomic.Value // string

func init() { systemLang.Store("en") }

// SetSystemDefault records the language used when the config says "auto".
func SetSystemDefault(lang string) {
	if lang == "id" || lang == "en" {
		systemLang.Store(lang)
	}
}

// Resolve maps a config language ("", "en", "id") to a concrete language.
func Resolve(cfgLang string) string {
	if cfgLang == "en" || cfgLang == "id" {
		return cfgLang
	}
	return systemLang.Load().(string)
}

// T returns the translated string for key, formatted with args.
func T(lang, key string, args ...any) string {
	table := en
	if lang == "id" {
		table = id
	}
	s, ok := table[key]
	if !ok {
		s, ok = en[key]
	}
	if !ok {
		return key
	}
	if len(args) > 0 {
		return fmt.Sprintf(s, args...)
	}
	return s
}

var en = map[string]string{
	"tray.tooltip":              "TsundereRoute: %s",
	"tray.status.primary":       "Using %s",
	"tray.status.secondary":     "Using %s (failover)",
	"tray.status.degraded":      "Using %s (degraded)",
	"tray.status.none":          "No connection",
	"tray.status.starting":      "Starting…",
	"tray.status.readonly":      "Monitoring only (not admin)",
	"tray.open":                 "Open TsundereRoute",
	"tray.widget":               "Show/hide widget",
	"tray.mode":                 "Mode",
	"tray.mode.auto":            "Auto",
	"tray.mode.primary":         "Force primary (%s)",
	"tray.mode.secondary":       "Force secondary (%s)",
	"tray.ask":                  "Ask before switching",
	"tray.autostart":            "Start at login",
	"tray.quit":                 "Quit",
	"elevation.cancelled.title": "Administrator Permission Required",
	"elevation.cancelled.body":  "TsundereRoute needs administrator permission to manage network route metrics.",
	"ui.missing.title":          "TsundereRoute UI Not Installed",
	"ui.missing.body":           "TsundereRoute.UI.exe was not found. Install the UI or set TSUNDEREROUTE_UI_PATH.",
	"notify.started.title":      "TsundereRoute is running",
	"notify.started.body":       "It lives in the tray now. Click the icon to open TsundereRoute.",
	"notify.readonly.title":     "Running without admin rights",
	"notify.readonly.body":      "Monitoring works, but switching connections needs administrator permission.",
	"notify.failover.title":     "Switched to %s",
	"notify.failover.body":      "%s stopped responding. Traffic now goes through %s.",
	"notify.ask.title":          "%s is down",
	"notify.ask.body":           "Switch to %s? This may use mobile data.",
	"notify.ask.switch":         "Switch now",
	"notify.ask.ignore":         "Not now",
	"notify.recovered.title":    "%s is back",
	"notify.recovered.body":     "Traffic is going through %s again.",
	"notify.recover.ask.body":   "Switch back to %s to save mobile data?",
	"notify.recover.switch":     "Switch back",
	"notify.roam.title":         "Wi-Fi is not responding",
	"notify.roam.body":          "Connect to '%s' instead?",
	"notify.roam.switch":        "Connect",
}

var id = map[string]string{
	"tray.tooltip":              "TsundereRoute: %s",
	"tray.status.primary":       "Pakai %s",
	"tray.status.secondary":     "Pakai %s (cadangan)",
	"tray.status.degraded":      "Pakai %s (terganggu)",
	"tray.status.none":          "Tidak ada koneksi",
	"tray.status.starting":      "Memulai…",
	"tray.status.readonly":      "Hanya memantau (bukan admin)",
	"tray.open":                 "Buka TsundereRoute",
	"tray.widget":               "Tampilkan/sembunyikan widget",
	"tray.mode":                 "Mode",
	"tray.mode.auto":            "Otomatis",
	"tray.mode.primary":         "Paksa utama (%s)",
	"tray.mode.secondary":       "Paksa cadangan (%s)",
	"tray.ask":                  "Tanya dulu sebelum pindah",
	"tray.autostart":            "Jalankan saat login",
	"tray.quit":                 "Keluar",
	"elevation.cancelled.title": "Izin Administrator Diperlukan",
	"elevation.cancelled.body":  "TsundereRoute memerlukan izin administrator untuk mengatur metrik rute jaringan.",
	"ui.missing.title":          "TsundereRoute UI Belum Terpasang",
	"ui.missing.body":           "TsundereRoute.UI.exe tidak ditemukan. Pasang UI atau atur TSUNDEREROUTE_UI_PATH.",
	"notify.started.title":      "TsundereRoute sudah jalan",
	"notify.started.body":       "Sekarang ada di tray. Klik ikonnya untuk membuka TsundereRoute.",
	"notify.readonly.title":     "Berjalan tanpa hak admin",
	"notify.readonly.body":      "Pemantauan tetap jalan, tapi pindah koneksi butuh izin administrator.",
	"notify.failover.title":     "Pindah ke %s",
	"notify.failover.body":      "%s tidak merespons. Lalu lintas sekarang lewat %s.",
	"notify.ask.title":          "%s putus",
	"notify.ask.body":           "Pindah ke %s? Ini bisa memakai kuota data.",
	"notify.ask.switch":         "Pindah sekarang",
	"notify.ask.ignore":         "Nanti saja",
	"notify.recovered.title":    "%s kembali normal",
	"notify.recovered.body":     "Lalu lintas sudah lewat %s lagi.",
	"notify.recover.ask.body":   "Balik ke %s supaya kuota hemat?",
	"notify.recover.switch":     "Balik",
	"notify.roam.title":         "Wi-Fi tidak merespons",
	"notify.roam.body":          "Sambungkan ke '%s' saja?",
	"notify.roam.switch":        "Sambungkan",
}
