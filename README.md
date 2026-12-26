<p align="center">
  <img src="assets/logo/logo.svg" width="128" alt="TsundereRoute logo" />
</p>

<h1 align="center">TsundereRoute</h1>

<p align="center">
  <em>"I-it's not like I wanted to use your hotspot or anything, b-baka! Ethernet just went down...!"</em>
</p>

TsundereRoute is a Windows network failover manager. When your wired (Ethernet) connection drops or becomes unreliable, it moves traffic to Wi-Fi or a mobile hotspot, and it moves back once the cable recovers. It also ships a Ping Tracer latency monitor with a floating widget, all wrapped in a native WinUI 3 app with a tsundere personality.

## Features

- **Automatic failover and recovery:** Watches your primary link and shifts Windows IPv4 route metrics to the secondary link when the primary fails or degrades. It restores the original priority once the primary is healthy again.
- **Wi-Fi priority and fallback hotspot:** Connects to your preferred Wi-Fi profiles when the wired link drops, and can fall back to a mobile hotspot.
- **Ping Tracer and floating widget:** Per-target latency and packet-loss graphs with rolling history, plus an always-on-top compact widget with pinned targets and down alerts.
- **Native Windows app:** A Fluent WinUI 3 dashboard, Ping Tracer, settings, and about page.
- **English and Indonesian:** The UI and installer switch language, or follow your system language.
- **Runs as a Windows service:** Every Windows user can use the app with their own settings, with no UAC prompt at sign-in.
- **Tray icon and notifications:** Status and mode switching from the notification area; alerts appear as tray balloons. A small always-on tray process keeps this running, and the full window only runs while it is open.
- **Windows installer:** A single x64 setup program that installs the service and Start Menu shortcuts.
- **In-app updates and diagnostics:** Tells you about new releases and installs them when you ask, and exports a masked diagnostics zip for bug reports.

## Install

1. Open the [Releases](https://github.com/DarkTama/TsundereRoute/releases) page and download `TsundereRoute-Setup-<version>.exe`.
2. Optionally verify the download against the matching `.sha256` file that is published with it.
3. Run the installer.

> **SmartScreen warning:** The installer is not code-signed yet, so Windows SmartScreen may show "Windows protected your PC". Click **More info**, then **Run anyway**, only if you downloaded the file from the official Releases page.

## Quick usage

- Launch **TsundereRoute** from the Start Menu to open the dashboard.
- **Dashboard** shows the current link state, the active route, and recent events.
- **Ping Tracer** shows latency and packet loss per target.
- **Settings** lets you pick adapters, thresholds, Wi-Fi priorities, and language.
- The floating widget is toggled with `TsundereRoute.UI.exe --widget` and stays on top of other windows.

## The service, tray and sign-in

- **Service:** Failover is done by the `TsundereRoute` Windows service (LocalSystem, automatic start). Installing it needs administrator rights once; using the app afterwards does not. The service logs to `%ProgramData%\TsundereRoute\logs`.
- **Tray:** A small tray process stays in the notification area. Closing the window (and the widget) ends the full app, and the tray reopens it on demand; **Quit** in the tray menu closes both, and the service keeps managing your routes.
- **Start at sign-in:** Turn on **Start TsundereRoute when I sign in** in Settings (or tick it during setup). It is a per-user entry that also appears in Task Manager > Startup apps, and disabling it there is respected.

## Updates

The app asks GitHub for the latest release a few minutes after it starts, at most once every 24 hours. Turn this off with **Check for updates automatically** in Settings, or check by hand on the About page. Prereleases are ignored, and development builds never check.

Nothing is installed on its own. **Update now** downloads the installer and its `.sha256` file to `%TEMP%\TsundereRoute-update`, refuses to continue if they do not match, and runs the installer silently. Windows asks for administrator approval, then the app comes back in the tray. The checksum comes from the same release as the installer, so it protects against a damaged download, not against a compromised release; the installer is not code-signed yet.

## Diagnostics

**Export diagnostics** on the About page saves a zip with the app, backend and Windows versions, the current status, your settings and the last 7 days of logs. Wi-Fi network names, IP and MAC addresses, user and computer names and the API token are replaced with placeholders. Loopback and the public DNS servers 1.1.1.1, 8.8.8.8 and 9.9.9.9 are kept. Host names you typed as ping targets are not masked, so look through the file before you share it.

## Privacy

TsundereRoute has no telemetry, analytics or accounts. It contacts only the ping targets you set and, once a day, GitHub for update checks (which you can turn off). The full policy is in [PRIVACY.md](PRIVACY.md) (Bahasa Indonesia: [PRIVACY.id.md](PRIVACY.id.md)).

## Where files are stored

- `%LOCALAPPDATA%\TsundereRoute`: each user's settings and UI state.
- `%ProgramData%\TsundereRoute\logs`: service logs and daily ping CSV logs. **Open log folder** on the About page opens it. The runtime file the service writes is in `%ProgramData%\TsundereRoute`.
- `%TEMP%\TsundereRoute-update`: update downloads, only while an update is installed.

Uninstalling keeps these folders. Delete them to remove all data.

## Configuration

Each Windows user has their own settings in `%LOCALAPPDATA%\TsundereRoute\tsundereroute.json`, and the service follows the user at the console. The service always listens on `127.0.0.1:9099` and writes ping logs to `%ProgramData%\TsundereRoute\logs`, whatever `listen_addr` and `pingmon.log_dir` say.

Settings are edited in the app. For manual configuration, start from [`tsundereroute.example.json`](tsundereroute.example.json), which documents every option, including failover thresholds, interface metrics, Wi-Fi priority SSIDs, notifications, language (`""`, `"en"`, `"id"`), and Ping Tracer presets.

Do not commit your personal configuration. Files named `*.local.json` are ignored by git.

## Build from source

### Prerequisites

- Windows 10 or 11 (x64)
- [Go](https://go.dev/dl/) (version from the `go` directive in [`go.mod`](go.mod))
- [.NET SDK 10](https://dotnet.microsoft.com/download) (the UI targets `net10.0-windows`)
- [PowerShell 7+](https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows)
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) (only needed to build the installer)

### Build the app and installer

```powershell
pwsh scripts/build.ps1
# Or set the version explicitly:
pwsh scripts/build.ps1 -Version 1.2.0
```

The script produces:

- `dist/app/TsundereRoute.exe`: the Go backend (Windows service)
- `dist/app/ui/`: the self-contained WinUI 3 app (`TsundereRoute.UI.exe`)
- `dist/app/tray/`: the NativeAOT tray process (`TsundereRoute.Tray.exe`)
- `dist/TsundereRoute-Setup-<version>.exe`: the Inno Setup installer

Without `-Version`, the version comes from `git describe --tags --always`.

### Run the backend without the service

From an administrator terminal, `go run ./cmd/tsundereroute` runs the engine in the console (without administrator rights it only monitors). Stop the installed service first: only one instance can run. The service itself is managed with `TsundereRoute.exe -service install|uninstall|start|stop`.

### Run the tests

```powershell
go vet ./...
go test ./...

dotnet build ui/TsundereRoute.UI.sln -c Release
dotnet test ui/TsundereRoute.UI.Tests
```

CI runs the same checks on every push and pull request. Release installers are built from version tags (`v*`) by the release workflow.

## Project layout

```text
cmd/tsundereroute/        Go backend entry point
internal/                 Backend packages (failover engine, routing, ICMP, Wi-Fi, API, i18n, ...)
ui/TsundereRoute.UI/      WinUI 3 desktop app and floating widget
ui/TsundereRoute.UI.Core/ Models, API and SSE clients, localization, view logic
ui/TsundereRoute.UI.Tests/ Unit tests for the UI core
installer/                Inno Setup script and Indonesian translation
scripts/                  Build scripts
assets/logo/              Logo sources
docs/                     Local API contract and developer notes
```

The local API is documented in [docs/api-contract.md](docs/api-contract.md). Developer notes for the WinUI app are in [docs/ui-dev-notes.md](docs/ui-dev-notes.md).

## Contributing

Bug reports and feature requests are welcome. Please use the issue templates. For pull requests, keep changes focused and make sure `go test ./...` and the .NET tests pass; the pull request template lists the checklist.

To report a security vulnerability, follow [SECURITY.md](SECURITY.md). Do not open a public issue for it.

## Changelog

See [CHANGELOG.md](CHANGELOG.md) for release notes.

## License

TsundereRoute is released under the [MIT License](LICENSE). Third-party notices are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
