# Diagnostics pack: traceroute/MTR, Wi-Fi signal, game-time notifications, outage history

Date: 2026-12-11. Status: approved 2026-12-11, implemented.

## Intent

Help the user answer "why did I get RTO in my game, and whose fault is it?" TsundereRoute already watches links and fails over; these features explain what happened. Primary user: the developer playing Helldivers 2 on PC, on a desktop (Ethernet + Wi-Fi) and an office laptop (Wi-Fi only).

## Goals / non-goals / anti-goals

- Goals: see per-hop loss/latency on each adapter side by side; a plain verdict (local network, ISP, or destination); a copyable report for the ISP; correlate RTO with Wi-Fi signal; know how often links failed today.
- Non-goals: background MTR recording while gaming (later), speed test, multi-link relay (parked, see docs/plans/2026-12-11-multilink-game-mode.md).
- Anti-goals: anything that slows or disturbs the game (probe load, focus-stealing popups); a verdict that blames the wrong party with false confidence.

## Approaches considered (traceroute UI)

- A. New "Traceroute" page in the navigation (chosen by the user). Room for two adapter columns, Ping Tracer untouched.
- B. Tab inside Ping Tracer: rejected, page already dense, higher regression risk.
Backend is the same for both.

## Feature 1-3: Traceroute / MTR page (one work package)

- Backend: new package `internal/trace` built on `internal/icmp` (already supports `ttl`, `StatusTTLExpired` with the answering hop address, and a source adapter IP). MTR loop: per round send TTL 1..maxHops (default 30) echoes, stop at the first hop that is the destination; rounds every 1 s; keep per hop: address, sent, received, loss %, last/avg/best/worst ms, jitter (stddev). Hops that never answer show "*". Reverse DNS lookup of hop names, async and cached, optional (off when it fails).
- Runs per adapter: one session per selected adapter (bind source IP of that adapter), both in parallel. Wi-Fi-only machines show one column.
- API (pattern of `/api/pingmon/*`): `POST /api/trace/start {target, adapters[], max_hops}`, `POST /api/trace/stop`, `GET /api/trace/stream` (SSE snapshots), `GET /api/trace/status`. One active trace at a time; it stops automatically when no UI client has been subscribed for 60 s (so a closed page does not keep probing).
- Verdict (pure function, unit-tested): look at loss that persists to the final hop. Loss on hop 1 (gateway) -> "local network / Wi-Fi"; loss starting at a later hop and continuing to the destination -> "ISP or beyond, starting at hop N"; loss only on intermediate hops that does not continue to the destination -> ignored (ICMP rate limiting, not real loss); destination unreachable -> "destination not answering". Needs a minimum sample (e.g. 20 rounds) before a verdict; until then "collecting data". Tsundere phrasing when quotes are on, neutral otherwise. EN + ID strings.
- Report: "Copy report" button puts plain text on the clipboard: date/time, target, per adapter a table (hop, host, loss, avg, worst), verdict. Optional "Copy as image" reusing the pattern of `Pages/PingTracer/LatencyReportImage.cs`.
- UI: target box (host or IP, with recent targets), adapter checkboxes, Start/Stop, per adapter a hop table, verdict banner on top. Localized EN + ID; nav item and `--page traceroute` per docs/ui-dev-notes.md.

## Feature 4: Wi-Fi signal on the Ping Tracer chart

- Backend samples the connected Wi-Fi adapter's signal quality (percent, and RSSI dBm when available via WLAN API) once per Ping Tracer interval and includes it in the pingmon stream/history. `internal/wifi` already reads `SignalPercent` for scans; add a "current connection signal" read.
- UI: optional secondary series (0-100 %) on the latency chart with its own axis, toggle "Show Wi-Fi signal", off on machines without Wi-Fi. CSV export gains a column.

## Feature 5: Quiet notifications while gaming

- Finding: Windows 11 Do Not Disturb already has automatic rules "When playing a game" and "When using an app in full-screen mode", and suppressed toasts land in the notification center. So the native platform covers most of it.
- Proposed scope (small): the UI checks `SHQueryUserNotificationState` before showing a toast or tray balloon; when the state is busy/fullscreen/D3D-fullscreen it holds the notification and, when the user returns, shows one summary toast ("2 failovers while you were playing"). Setting "Hold notifications while a game is full screen", default on. UI-only change (notifications are displayed by the UI process, `Services/NotificationService.cs`).

## Feature 6: Daily outage history

- Engine records per day and per link: number of failovers, total time down, number of probe losses (RTO count); persisted in a small JSON file next to the existing per-user data, kept 30 days.
- API `GET /api/history?days=7`. UI: a "Today" card on the Dashboard (failovers, downtime per link, RTO count) and a 7-day mini table. History is separate from the events list: the events "Clear" button does not erase it.

## Constraints

- Go service + WinUI 3 (.NET 10) UI, existing patterns (SSE, `AppServices`, `StringCatalog` with EN/ID parity test).
- Probe load stays light: MTR 1 round/s, max 30 hops, small payload.
- No new third-party dependencies.
- Each feature on its own branch/worktree; conventional commits; tests per feature.

## Left to the builder

Exact layout and visuals, file names inside the new package, chart styling, JSON schema details, number formatting.
