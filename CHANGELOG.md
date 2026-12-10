# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project uses [semantic versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- Native WinUI 3 desktop app (`TsundereRoute.UI.exe`) with a Fluent dashboard, Ping Tracer, settings, and about pages.
- Ping Tracer multi-host latency monitor with per-target graphs, rolling history, and daily CSV logging.
- Floating always-on-top widget with a compact sparkline view, pinned targets, and down alerts.
- English and Indonesian localization for the app and the installer, with live language switching.
- Inno Setup 6 installer with Start Menu shortcuts.
- Windows service backend with per-user settings, so every Windows user can use the app without a UAC prompt.
- Tray icon, Windows notifications and a "Start TsundereRoute when I sign in" setting in the app.
- Tsundere quotes in English and Indonesian in notifications and on the Dashboard, with a "Tsundere quotes" setting that is on by default.
- Coral "Blush Junction" logo across the app, tray, widget, and installer.
- Update check against GitHub Releases (once a day, can be turned off) with an "Update now" button that downloads the installer, verifies its SHA-256 and installs it silently.
- "Export diagnostics" on the About page: a zip with versions, settings and recent logs, with network names, addresses, user names and tokens masked.

### Changed

- Replaced the earlier interface with the native WinUI 3 app, which talks to the Go backend through its loopback, token-authenticated local API.
- Autostart no longer uses a Task Scheduler task, and the `tsundereroute://` protocol handler is gone.

### Fixed

- Console windows of child processes are hidden, so launching network commands no longer flashes terminal windows.
