// Package i18n holds the small set of user-facing strings produced by the Go
// side (notification texts). The native UI has its own dictionary.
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
	"notify.failover.title":   "Switched to %s",
	"notify.failover.body":    "%s stopped responding. Traffic now goes through %s.",
	"notify.ask.title":        "%s is down",
	"notify.ask.body":         "Switch to %s? This may use mobile data.",
	"notify.ask.switch":       "Switch now",
	"notify.ask.ignore":       "Not now",
	"notify.recovered.title":  "%s is back",
	"notify.recovered.body":   "Traffic is going through %s again.",
	"notify.recover.ask.body": "Switch back to %s to save mobile data?",
	"notify.recover.switch":   "Switch back",
	"notify.roam.title":       "Wi-Fi is not responding",
	"notify.roam.body":        "Connect to '%s' instead?",
	"notify.roam.switch":      "Connect",

	// Used instead of the plain texts while tsundere quotes are on.
	"notify.ask.tsundere.title":       "Cable is sulking!",
	"notify.ask.tsundere.body":        "Ethernet is 100% RTO! Want to borrow your hotspot data, baka?!",
	"notify.recovered.tsundere.title": "Ethernet recovered!",
	"notify.recovered.tsundere.body":  "Ethernet is healed! Let's go back to cable so your phone data lasts!",
}

var id = map[string]string{
	"notify.failover.title":   "Pindah ke %s",
	"notify.failover.body":    "%s tidak merespons. Lalu lintas sekarang lewat %s.",
	"notify.ask.title":        "%s putus",
	"notify.ask.body":         "Pindah ke %s? Ini bisa memakai kuota data.",
	"notify.ask.switch":       "Pindah sekarang",
	"notify.ask.ignore":       "Nanti saja",
	"notify.recovered.title":  "%s kembali normal",
	"notify.recovered.body":   "Lalu lintas sudah lewat %s lagi.",
	"notify.recover.ask.body": "Balik ke %s supaya kuota hemat?",
	"notify.recover.switch":   "Balik",
	"notify.roam.title":       "Wi-Fi tidak merespons",
	"notify.roam.body":        "Sambungkan ke '%s' saja?",
	"notify.roam.switch":      "Sambungkan",

	"notify.ask.tsundere.title":       "Jalur Kabel Ngambek!",
	"notify.ask.tsundere.body":        "Ethernet lagi 100% RTO tuh! Mau pinjem kuota hotspot kamu gak, baka?!",
	"notify.recovered.tsundere.title": "Ethernet Pulih!",
	"notify.recovered.tsundere.body":  "Ethernet udah sembuh! Balik ke kabel sekarang yuk biar kuota HP kamu hemat!",
}
