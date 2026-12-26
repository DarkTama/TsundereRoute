# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project uses [semantic versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Changed

- The tray icon, notifications, daily update check and sign-in entry moved to a small NativeAOT process (`TsundereRoute.Tray.exe`). The WinUI app now exits completely when its window and the widget are closed, and reopens on the page you left. Notifications are Windows toasts with their buttons again, shown by the tray; the tray menu has an "Update to x.y.z" entry when a release is waiting.

## [0.3.0] - 2026-12-11

### Added

- Settings Wi-Fi priority list and SSID suggestions now display live signal bars, signal percentage, a Connected badge, and out-of-range status via `GET /api/wifi/networks`.
- VPN indicator: the Dashboard shows a "VPN: <name>" badge (and labels the link latency as gateway latency while a VPN carries traffic), and the desktop widget shows a shield icon with the VPN name in its tooltip. Windows RAS/PPP VPNs, Cloudflare WARP, Tailscale/WireGuard exit nodes, and other virtual VPN adapters with Internet connectivity are detected.
- Ping Tracer marks VPN connect, disconnect, and switch events on the chart (clustered, non-overlapping labels with hover details). History and stream responses carry `vpn_changes`, and CSV exports have a trailing `vpn` column.
- Ping Tracer RTO summary: a per-host table, plus an events list that shows only significant events (gateway involved, two or more hosts, or at least 3 s) with a "Show all" toggle.
- Copy/Save image reports are a fixed 1200x1200 square with capped detail sections (hosts, VPN events, significant events) and "+N more" counts instead of growing taller.

### Changed

- The Ping Tracer Y axis scales to the 98th percentile so a single spike no longer flattens the chart; clipped spikes are marked with a caret and their tooltip shows the real value.
- The Wi-Fi signal lane and legend are hidden when only Ethernet carried traffic during the shown period.

### Fixed

- Wi-Fi roaming, fallback, and failback check visible networks and signal strength so roaming no longer gets stuck retrying an out-of-range or failing SSID.
- A link carrying a full-tunnel VPN is no longer reported as down (probe errors 10051/10065/10013 are treated as VPN-routed when Windows reports Internet connectivity).
- Turning a VPN on or off, or switching between VPNs, no longer flaps the link to down or makes the VPN badge flicker; a single gateway ping failure now counts toward the failover threshold instead of marking the link down immediately.
- The Dashboard SSID badge updates right after a Wi-Fi connect instead of showing the previous network.
- Copy/Save image retries when the clipboard is busy or the first render is empty, and the error message shows the error type and code when Windows gives no message.

## [0.2.0] - 2026-12-11

### Added

- Wi-Fi-only mode for PCs without an Ethernet port: choose "None (Wi-Fi only)" as the primary adapter. A fresh install on such a PC selects it automatically; saved settings are not changed.
- Traceroute / MTR page with per-adapter parallel traces, packet-loss origin verdict, and copyable text/image reports for ISPs.
- Daily per-link outage history (`GET /api/history?days=7`, 30-day persistence in `outage-history.json`) with a Dashboard "Today" summary card and 7-day table.
- Ping Tracer shows the connected Wi-Fi signal quality (0–100%, sampled at most once per second) in a colour-coded lane under the latency chart, with a "Show Wi-Fi signal" toggle, history/stream fields, and a trailing CSV column (`wifi_signal_percent`).
- Hold notifications while a full-screen game or presentation is active and show one summary afterward (with a "Hold notifications while a game is full screen" setting, on by default).

### Fixed

- A configured adapter that does not exist no longer causes "Metric Initialization Error" and "Metric Apply Error" events.

## [0.1.0] - 2026-12-11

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
- Privacy policy in English and Indonesian (`PRIVACY.md`, `PRIVACY.id.md`), shown on an installer page before installation and linked from the README and the About page.
- "Open log folder" button on the About page, next to Export diagnostics.
- Installer Welcome and Finish pages show the coral logo on white, with images for each Windows display scale.
- High ping limit `pingmon.high_ping_ms` (default 100 ms, range 20 to 2000). The widget shows the latency number in caution orange above it and draws the part of the sparkline above it in orange; the red RTO bars are unchanged.
- Settings adapter dropdowns hide virtual and tunnel adapters (Wi-Fi Direct, Bluetooth PAN, TAP/TUN, Hyper-V vEthernet, VPN) by default; a "Show all adapters" checkbox shows them. A configured adapter is always listed. `/api/adapters` now returns a `virtual` flag for this.
- Ping Tracer marks timeouts on the chart (red dashed bridge and ✕ with a tooltip, red ticks on the time axis) and latency above the high ping limit (orange line, area and highlight).
- "High ping limit" setting; a saved value applies to the open widget and Ping Tracer right away.
- Ping Tracer shows a summary of the time range (connection, average loss, RTO events) and a list of RTO events, and can copy or save a 1200 px latency report image.

### Changed

- Replaced the earlier interface with the native WinUI 3 app, which talks to the Go backend through its loopback, token-authenticated local API.
- Autostart no longer uses a Task Scheduler task, and the `tsundereroute://` protocol handler is gone.
- The installer Finish page no longer lists the settings and log folders; the README has a "Where files are stored" section instead.
- Widget "host down" rows show only the host name (for example `instagram.com · no reply 337 s`); the full `host [ip]` is in the row's tooltip. An IP target shows the IP.
- The Ping Tracer time axis shows wall-clock times, and its ten chart colours are easier to tell apart.
- Pages use the full window width on wide windows: Ping Tracer and Dashboard stretch to the window, and on a page at least 1400 px wide the Dashboard's "Carrying traffic" and "Recent events" cards sit side by side. Settings and About keep a column of at most 1100 px, centered in the window; the Settings save bar lines up with that column.

### Fixed

- Console windows of child processes are hidden, so launching network commands no longer flashes terminal windows.

[Unreleased]: https://github.com/DarkTama/TsundereRoute/compare/v0.3.0...HEAD
[0.3.0]: https://github.com/DarkTama/TsundereRoute/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/DarkTama/TsundereRoute/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/DarkTama/TsundereRoute/releases/tag/v0.1.0
