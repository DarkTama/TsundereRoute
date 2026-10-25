# 🎀 TsundereRoute

> *"I-it's not like I wanted to use your mobile hotspot or anything, b-baka! Ethernet just went down...!"*

**TsundereRoute** is a smart automatic network connection failover controller and interface metric manager for Windows written in Go.

When your primary wired connection (Ethernet) fails or experiences high packet loss, TsundereRoute automatically alters Windows IPv4 route metrics to prioritize your secondary connection (Wi-Fi or Mobile Hotspot), triggers Wi-Fi profile connections, and restores priority the second your cable recovers—all while expressing mild annoyance and tsundere commentary through an embedded real-time web dashboard.

---

## ✨ Features

- **⚡ Smart Outbound Probing:** Probes multiple upstream DNS/IP targets (e.g. `1.1.1.1:53`, `8.8.8.8:53`) concurrently by binding to individual adapter IPv4 addresses via custom `net.Dialer`.
- **📊 Real-Time Rolling Statistics:** Calculates rolling packet loss %, average/min/max round-trip latency, and maintains a rolling sample history.
- **📈 Ping Tracer Multi-Host Latency Monitor:** PingTracer-style per-target ICMP latency and packet loss visualization with sub-millisecond precision, in-memory ring buffer, configurable presets, CSV daily logging with size/age rotation, and dedicated `/pingtracer` canvas viewer. Runs non-admin via native Win32 `IcmpSendEcho2Ex`.
- **🛡️ Seamless Windows Metric Switching:** Adjusts Windows interface metrics (`netsh interface ipv4 set interface`) on the fly (lower metric = higher routing priority).
- **🔄 Graceful Route Metric Restore:** Automatically restores your machine's original interface metrics upon exit (`Ctrl+C` or termination signals).
- **📶 Mobile Hotspot / Wi-Fi Automation:** Detects when primary Ethernet drops and can automatically trigger connection to saved fallback Wi-Fi profiles/hotspots (`netsh wlan connect`).
- **🎀 Tsundere Mood Engine:** Real-time dynamic tsundere dialogue reacting to failover events, degraded connections, manual overrides, and recovery.
- **💻 Embedded Modern Web Dashboard:**
  - Served locally at `http://127.0.0.1:9099`.
  - Dark-mode aesthetic with live SVG latency sparkline charts.
  - Manual override controls (**Auto Failover**, **Force Ethernet**, **Force Wi-Fi**).
  - Quick Wi-Fi Hotspot profile selector.
  - Live timeline event log.
  - Server-Sent Events (SSE) stream for zero-polling live synchronization.
  - **Zero external CDN dependencies**—works 100% offline during complete internet dropouts.

---

## 🏗️ Architecture Overview

```
TsundereRoute/
├── cmd/
│   └── tsundereroute/
│       └── main.go               # Entry point, CLI flags, graceful shutdown signal hooks
├── internal/
│   ├── config/
│   │   ├── config.go             # JSON config persistence, validation & defaults
│   │   └── config_test.go
│   ├── engine/
│   │   ├── engine.go             # Failover state machine, Tsundere quotes & event ring buffer
│   │   └── engine_test.go
│   ├── probe/
│   │   ├── prober.go             # Socket binding, parallel target health probing & rolling stats
│   │   └── prober_test.go
│   ├── routing/
│   │   ├── metric.go             # Windows netsh IPv4 metric management & backup/restore
│   │   └── metric_test.go
│   ├── server/
│   │   ├── server.go             # Embedded HTTP server, REST API & SSE event stream
│   │   └── server_test.go
│   └── wifi/
│       └── wifi.go               # Windows WLAN profile inspection & connection manager
├── web/
│   ├── web.go                    # Go 1.16+ embed.FS declaration
│   ├── index.html                # Responsive dark-mode dashboard
│   ├── style.css                 # Sleek dark theme with neon and tsundere accents
│   └── app.js                    # Reactive frontend, SVG sparklines, SSE client
├── tsundereroute.json            # Default configuration file
└── README.md
```

---

## 📋 Prerequisites

- **Windows 10 / 11 / Windows Server** (amd64 or arm64)
- **Administrator Privileges:** Modifying Windows network interface routing metrics requires running Command Prompt / PowerShell as **Administrator**.
  > *Note: If run without Administrator rights, health probing, the dashboard, and Wi-Fi profile scanning will still work, but TsundereRoute will display a warning and metric modification commands will be blocked by the OS.*
- **Go 1.23+** (if building from source)

---

## 🚀 Setup & Build

### 1. Clone & Build
```powershell
git clone https://github.com/DarkTama/TsundereRoute.git
cd TsundereRoute

# Run all unit tests
go test -v ./...

# Build executable
go build -v ./cmd/tsundereroute
```

This outputs `tsundereroute.exe`.

### 2. Run
Launch an **Elevated (Run as Administrator)** PowerShell or CMD:
```powershell
./tsundereroute.exe
```

CLI options:
```powershell
./tsundereroute.exe -h
  -config string
        Path to configuration file (default "tsundereroute.json")
  -port int
        Override HTTP web dashboard port (e.g. 9099)
  -primary string
        Override primary adapter name (e.g. 'Ethernet' or 'Ethernet 2')
  -secondary string
        Override secondary adapter name (e.g. 'Wi-Fi')
  -version
        Show version and exit
```

---

## ⚙️ Configuration (`tsundereroute.json`)

If `tsundereroute.json` does not exist when launched, TsundereRoute will automatically create one with sensible defaults:

```json
{
  "listen_addr": "127.0.0.1:9099",
  "primary_adapter": "Ethernet",
  "secondary_adapter": "Wi-Fi",
  "fallback_ssids": [
    "My_Phone_Hotspot",
    "Mobile Hotspot",
    "Hotspot"
  ],
  "probe_targets": [
    "1.1.1.1:53",
    "8.8.8.8:53",
    "9.9.9.9:53"
  ],
  "probe_interval_ms": 2000,
  "probe_timeout_ms": 1500,
  "failover_threshold": 3,
  "recovery_threshold": 2,
  "primary_active_metric": 10,
  "primary_inactive_metric": 50,
  "secondary_active_metric": 15,
  "secondary_inactive_metric": 60,
  "auto_failover": true,
  "auto_connect_fallback_wifi": true
}
```

- **`primary_adapter` / `secondary_adapter`**: Target adapter names. TsundereRoute automatically resolves fuzzy names (e.g. `Ethernet` will match `Ethernet 2`).
- **`probe_targets`**: Host:Port targets queried over TCP via the adapter's local IP. DNS port 53 is ideal as it responds rapidly and is rarely firewalled.
- **`failover_threshold`**: Consecutive probe failures before switching metrics to secondary.
- **`recovery_threshold`**: Consecutive probe successes before restoring metrics to primary.
- **`fallback_ssids`**: SSIDs/profiles TsundereRoute will attempt connecting to when Ethernet drops.

---

## 🌐 Web Dashboard

Once started, open your browser at:
👉 **[http://127.0.0.1:9099](http://127.0.0.1:9099)**

### Dashboard Features:
1. **Live Status Badges:** Admin privilege status, current active link, and system uptime.
2. **Tsundere Dialogue Bubble:** Real-time personality feedback and clickable "Pout" interactions.
3. **Primary & Secondary Link Cards:** Real-time IP address, Windows metric, live latency, packet loss %, and SVG sparkline history.
4. **Routing Controls:**
   - **Auto Failover:** Default mode with automatic switching.
   - **Force Ethernet:** Locks metric priority to primary.
   - **Force Wi-Fi:** Locks metric priority to secondary.
5. **Wi-Fi Hotspot Switcher:** Dropdown of available saved Wi-Fi profiles with one-click connection.
6. **Live Event Log:** Chronological timeline of route adjustments, probe failures, and recoveries.
7. **Settings Modal:** Edit and save configuration directly from the browser.

---

## 🔌 REST API Endpoints

| Method | Endpoint | Description |
|---|---|---|
| `GET` | `/api/status` | Returns complete JSON state (metrics, latency, Wi-Fi status, quote) |
| `POST` | `/api/switch` | Sets mode (`{"mode": "auto" \| "force_primary" \| "force_secondary"}`) |
| `GET` | `/api/config` | Retrieves current configuration |
| `POST` | `/api/config` | Updates configuration on the fly and saves to disk |
| `GET` | `/api/wifi/profiles` | Lists system Wi-Fi profiles |
| `POST` | `/api/wifi/connect` | Triggers connection to a Wi-Fi profile (`{"profile": "MyHotspot"}`) |
| `POST` | `/api/events/clear` | Clears recent event logs |
| `GET` | `/api/events` | Server-Sent Events (SSE) real-time stream |
| `GET` | `/api/pingmon/status` | Returns Ping Tracer status, target summaries, and rolling stats |
| `GET` | `/api/pingmon/history?target=<id>&since=<ms>` | Returns historical sample triples `[t, rtt, status]` |
| `GET` | `/api/pingmon/stream` | Batched Server-Sent Events (SSE) stream (~1s) |
| `POST` | `/api/pingmon/start` | Starts the latency monitor |
| `POST` | `/api/pingmon/stop` | Halts ping sessions (keeps history for display) |
| `GET` | `/api/pingmon/config` | Retrieves Ping Tracer configuration |
| `POST` | `/api/pingmon/config` | Updates Ping Tracer configuration and presets |
| `GET` | `/api/pingmon/export.csv` | Exports current in-memory samples across all targets as CSV |

---

## 📈 Ping Tracer (`/pingtracer`)

TsundereRoute features a multi-host latency monitor inspired by [bp2008/pingtracer](https://github.com/bp2008/pingtracer). It operates independently of failover decisions and provides real-time visibility into connection quality across multiple destinations.

### Features
- **Non-Admin ICMP:** Uses `iphlpapi.dll`'s `IcmpSendEcho2Ex`, operating completely without Administrator rights.
- **Dynamic Gateway Target:** Use `"gateway"` as a target to automatically resolve to the primary adapter's default gateway.
- **High-Resolution Canvas:** Dedicated `/pingtracer` page with per-target canvas strip, RTT bars (green), timeout indicators (red), blocked sends (amber), overlay stats `loss% [last,avg,max] name [ip]`, and time axis.
- **Scales & Navigation:** Linear, logarithmic, and fixed scales (100ms, 200ms, 500ms). Keyboard navigation via <kbd>Home</kbd>, <kbd>End</kbd>, <kbd>PgUp</kbd>, <kbd>PgDn</kbd>, and <kbd>Space</kbd>.
- **Daily CSV Logging:** Asynchronous non-blocking writer with daily file rotation (`pingtracer-YYYY-MM-DD.csv`), configurable retention days, and total disk size cap.

### Configuration (`pingmon` section)
```json
{
  "pingmon": {
    "autostart": true,
    "interval_ms": 1000,
    "timeout_ms": 1000,
    "source": "auto",
    "retention_min": 60,
    "stats_window_sec": 300,
    "log_mode": "failures",
    "log_dir": "",
    "log_retention_days": 14,
    "log_max_mb": 200,
    "active_preset": "Default",
    "presets": [
      {
        "name": "Default",
        "targets": ["gateway", "1.1.1.1", "8.8.8.8", "google.com", "youtube.com"]
      }
    ]
  }
}
```

---

## 🔒 Graceful Shutdown & Metric Restore

When TsundereRoute exits via `Ctrl+C` or termination signal, it intercepts the signal and restores the original Windows interface metrics that were saved upon launch. Your network configuration is returned to its initial state automatically.

---

## 📄 License

MIT License. Crafted with ❤️ and subtle tsundere attitude.
