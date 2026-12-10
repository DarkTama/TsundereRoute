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
- **Windows installer:** A single x64 setup program with Start Menu shortcuts and a `tsundereroute://` protocol handler for notification actions.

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

## Configuration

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

- `dist/app/TsundereRoute.exe`: the Go backend
- `dist/app/ui/`: the self-contained WinUI 3 app (`TsundereRoute.UI.exe`)
- `dist/TsundereRoute-Setup-<version>.exe`: the Inno Setup installer

Without `-Version`, the version comes from `git describe --tags --always`.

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
