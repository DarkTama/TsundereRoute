# 🎀 TsundereRoute

> *"I-it's not like I wanted to use your mobile hotspot or anything, b-baka! Ethernet just went down...!"*

**TsundereRoute** is a smart automatic network connection failover controller and interface metric manager for Windows, consisting of an elevated Go background service (`TsundereRoute.exe`) and a native WinUI 3 companion app (`TsundereRoute.UI.exe`).

When your primary wired connection (Ethernet) fails or experiences high packet loss, TsundereRoute automatically alters Windows IPv4 route metrics to prioritize your secondary connection (Wi-Fi or Mobile Hotspot), triggers Wi-Fi profile connections, and restores priority the second your cable recovers—with a system tray controller, native WinUI 3 dashboard, always-on-top PingTracer widget, and interactive Windows toast notifications.

---

## ✨ Features

- **⚡ Smart Outbound Probing:** Probes multiple upstream DNS/IP targets (e.g. `1.1.1.1:53`, `8.8.8.8:53`) concurrently by binding to individual adapter IPv4 addresses via custom `net.Dialer`.
- **📊 Real-Time Rolling Statistics:** Calculates rolling packet loss %, average/min/max round-trip latency, and maintains a rolling sample history.
- **📈 Ping Tracer Multi-Host Latency Monitor:** Per-target ICMP latency and packet loss visualization with sub-millisecond precision, in-memory ring buffer, configurable presets, and daily CSV logging (`IcmpSendEcho2Ex`).
- **🛡️ Seamless Windows Metric Switching:** Adjusts Windows interface metrics (`netsh interface ipv4 set interface`) on the fly (lower metric = higher routing priority) and restores original metrics on exit.
- **📶 Mobile Hotspot / Wi-Fi Automation:** Detects when primary Ethernet drops and can automatically connect to prioritized Wi-Fi profiles/hotspots (`netsh wlan connect`).
- **🖥️ Native WinUI 3 App, Tray & Floating Widget:**
  - **System Tray (`TsundereRoute.exe`):** Runs elevated in the notification area with color-coded link status icon, quick mode switching, autostart toggle, and one-click UI/widget launch (un-elevated).
  - **Native Desktop App (`ui/TsundereRoute.UI.exe`):** Fluent WinUI 3 interface with Dashboard, Ping Tracer, Settings (adapter pickers, sensitivity presets), and About pages, localized in English and Indonesian.
  - **Floating Widget (`--widget`):** Always-on-top compact PingTracer sparkline & link status widget.
- **🔔 Interactive Windows Toasts:** Supports `ask_first` and recovery toast buttons wired through the `tsundereroute://` protocol.

---

## 📦 Installing

Download and run **`TsundereRoute-Setup-<version>.exe`** (x64, requires Administrator privileges):

- Installs to `C:\Program Files\TsundereRoute\` (`TsundereRoute.exe` + `ui\TsundereRoute.UI.exe`).
- Registers the `tsundereroute://` URL protocol handler under `HKLM\Software\Classes\tsundereroute`.
- Optionally creates a Windows Task Scheduler logon task ("Start TsundereRoute when I sign in", checked by default) so the elevated tray backend starts without UAC prompts at sign-in.
- Adds a Start Menu shortcut (and an optional Desktop shortcut).
- Configuration (`tsundereroute.json`), `runtime.json`, and logs (`tsundereroute.log`) are stored in `%LOCALAPPDATA%\TsundereRoute\` and are preserved on uninstall.

---

## 🏗️ Architecture Overview

```
TsundereRoute/
├── cmd/
│   └── tsundereroute/
│       └── main.go               # Backend entry point, CLI flags, UAC elevation, shutdown hooks
├── internal/
│   ├── config/                   # JSON config persistence, validation & defaults
│   ├── desktop/                  # Windows tray helpers, config/data paths, Task Scheduler autostart
│   ├── engine/                   # Failover state machine, mood dialogue & event ring buffer
│   ├── i18n/                     # Backend localization (en / id)
│   ├── icmp/                     # Native Win32 IcmpSendEcho2Ex wrapper
│   ├── notify/                   # Windows toast notifications & tsundereroute:// action parser
│   ├── pingmon/                  # Multi-host ICMP monitor & daily CSV log writer
│   ├── probe/                    # Socket-bound TCP/DNS probing & rolling stats
│   ├── routing/                  # Windows IPv4 metric management & adapter enumeration
│   ├── server/                   # Loopback-only authenticated REST/SSE API & runtime.json
│   ├── tray/                     # Notification-area icon & menu
│   └── wifi/                     # Windows WLAN profile inspection & connection manager
├── ui/
│   ├── TsundereRoute.UI/         # WinUI 3 native desktop app & floating widget (.NET 10 / WinAppSDK)
│   ├── TsundereRoute.UI.Core/    # Models, API/SSE clients, localization, view logic
│   └── TsundereRoute.UI.Tests/   # xUnit tests for UI Core
├── installer/
│   ├── TsundereRoute.iss         # Inno Setup 6 installer script
│   └── Indonesian.isl            # Indonesian translation for Inno Setup
├── scripts/
│   └── build.ps1                 # One-command build & installer packaging script (pwsh 7)
├── docs/
│   ├── api-contract.md           # Local API & runtime.json contract
│   └── ui-dev-notes.md           # WinUI 3 developer notes
└── README.md
```

---

## 🛠️ Building from Source

### Prerequisites
- **Windows 10 / 11** (x64)
- **PowerShell 7+** (`pwsh`)
- **Go 1.27+**
- **.NET SDK 10.0+** (with Windows App SDK build tools)
- **Inno Setup 6** (`ISCC.exe` on `PATH`, `%LOCALAPPDATA%\Programs\Inno Setup 6`, or `Program Files`)

### One-Command Release Build
```powershell
pwsh scripts/build.ps1
# Or specify an explicit version:
pwsh scripts/build.ps1 -Version 1.2.0
```

This produces:
- `dist/app/TsundereRoute.exe` (Go GUI tray backend)
- `dist/app/ui/` (self-contained WinUI 3 `TsundereRoute.UI.exe` + WinAppSDK runtime)
- `dist/TsundereRoute-Setup-<version>.exe` (Inno Setup installer)

### Running Tests
```powershell
go build ./...
go vet ./...
go test -count=1 ./...

dotnet build ui/TsundereRoute.UI.sln -c Release -p:Platform=x64
dotnet test ui/TsundereRoute.UI.Tests
```

---

## 💻 Development Run (`-no-elevate`)

You can run both the Go backend and WinUI 3 frontend without triggering UAC elevation (monitoring, Ping Tracer, and UI/API testing work in read-only metric mode; route metric modification requires Administrator rights):

```powershell
# Terminal 1: start the backend without UAC elevation
go run ./cmd/tsundereroute -no-elevate

# Terminal 2: launch the WinUI 3 app
dotnet run --project ui/TsundereRoute.UI -p:Platform=x64
```

Or run the packaged `dist/app/` layout directly:
```powershell
./dist/app/TsundereRoute.exe -no-elevate
./dist/app/ui/TsundereRoute.UI.exe
```

### Configuration Path Resolution Order
1. Explicit `-config <path>` flag
2. `./tsundereroute.json` in the current working directory (if it exists — dev workflow)
3. `<exe dir>\tsundereroute.json` next to `TsundereRoute.exe` (if it exists — portable mode)
4. `%LOCALAPPDATA%\TsundereRoute\tsundereroute.json` (created with defaults on first run — installed mode)

### Backend CLI Flags
```text
-config string     Path to configuration file (default "tsundereroute.json")
-port int          Override HTTP API server port (e.g. 9099)
-primary string    Override primary adapter name (e.g. 'Ethernet')
-secondary string  Override secondary adapter name (e.g. 'Wi-Fi')
-action string     Forward a toast/protocol action ('switch_secondary' or 'tsundereroute://action?cmd=...') and exit
-autostart string  Configure Windows logon autostart task ('on' or 'off') and exit (requires admin)
-quit              Ask the running TsundereRoute instance to exit cleanly and wait up to 10s
-show-ui           Open the native UI window on startup
-no-elevate        Skip UAC elevation (for development and testing)
-background        Start in background tray mode
-version           Show version and exit
```

### UI CLI Flags
```text
--show             Show and focus the main window
--widget           Toggle the floating PingTracer widget
--page <name>      Navigate directly to dashboard, pingtracer, settings, or about
```

---

## ⚙️ Configuration (`tsundereroute.json`)

If no config file is found in the working directory or executable directory, TsundereRoute creates `%LOCALAPPDATA%\TsundereRoute\tsundereroute.json` with sensible defaults on first run. See `tsundereroute.example.json` in the repository root for a full example (copy it to `tsundereroute.json` for the dev workflow), including failover thresholds, interface metrics, Wi-Fi priority SSIDs, toast notifications, language (`""`, `"en"`, `"id"`), and `pingmon` presets.

---

## 🔌 Local API

The backend binds loopback only (default `127.0.0.1:9099`), generates a per-run random Bearer token written to `%LOCALAPPDATA%\TsundereRoute\runtime.json`, and rejects requests containing an `Origin` header (`403 Forbidden`). See [docs/api-contract.md](docs/api-contract.md) for the full endpoint specification.

---

## 🔒 Graceful Shutdown & Metric Restore

When TsundereRoute exits via the tray **Quit** menu, `TsundereRoute.exe -quit` (`POST /api/quit`), `Ctrl+C`, or Windows logoff/shutdown, it restores the original Windows interface metrics saved at launch and deletes `runtime.json`.

---

## 📄 License

MIT License. Crafted with ❤️ and subtle tsundere attitude.
