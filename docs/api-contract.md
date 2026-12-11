# TsundereRoute local API contract (native UI)

This is the contract between the Go backend (`TsundereRoute.exe`, the `TsundereRoute` Windows service running as LocalSystem) and the WinUI 3 app (`TsundereRoute.UI.exe`, runs as a normal user). Backend and UI are built in parallel against it. If you need a change, ask the coordinator first. Do not change the contract on your own.

## Discovery and auth

- The service listens on `127.0.0.1:9099` (it ignores the per-user `listen_addr`; `-port` overrides it). A foreground (development) backend listens on `config.listen_addr`. Both bind loopback only.
- At every start the backend generates a random token: 32 bytes from `crypto/rand`, hex-encoded.
- It then writes `runtime.json` atomically (temp file + rename):
  ```json
  {"base_url": "http://127.0.0.1:9099", "token": "<hex>", "pid": 1234, "version": "x.y.z"}
  ```
  - Service: `%ProgramData%\TsundereRoute\runtime.json`, with a protected ACL: SYSTEM and Administrators full control, INTERACTIVE (`S-1-5-4`) read.
  - Foreground backend: `%LOCALAPPDATA%\TsundereRoute\runtime.json`.
- On clean shutdown the backend deletes `runtime.json`.
- The UI reads the ProgramData file first, then the LOCALAPPDATA one. If neither names a running pid, the UI shows "backend not running" and retries every 2 s.
- **Every** `/api/*` request must carry `Authorization: Bearer <token>`. This includes SSE streams.
  - Missing or wrong token → `401 {"error":"unauthorized"}`.
  - Compare tokens with `crypto/subtle.ConstantTimeCompare`.
- Any request that has an `Origin` header → `403 {"error":"forbidden"}`. This blocks browser CSRF now that there is no web UI.

## Per-user settings

- The service uses the settings of the user at the physical console: `%LOCALAPPDATA%\TsundereRoute\tsundereroute.json` of that user, created with defaults if missing. It reads and writes the file with that user's rights.
- On logon, logoff, console connect and unlock it reloads the file and re-applies mode, adapters and Ping Tracer settings. With nobody logged on it keeps the last settings (defaults after boot) and does not save.
- All writing endpoints (`/api/config`, `/api/mode`, `/api/pingmon/*`) change the console user's file.
- The service ignores `pingmon.log_dir`; ping logs always go to `%ProgramData%\TsundereRoute\logs`.

## Conventions

- JSON field names are snake_case.
- Errors use the shape `{"error": "<message>"}` with a 4xx/5xx status code.
- Enums:
  - `mode`: `auto` | `force_primary` | `force_secondary`
  - `active_link`: `primary` | `secondary` | `none`
  - `state`: `UNKNOWN` | `HEALTHY` | `DEGRADED` | `DOWN` | `DISCONNECTED`
- SSE:
  - `Content-Type: text/event-stream`, `Cache-Control: no-cache`.
  - Each message is `event: <name>\ndata: <json>\n\n`.
  - Send a `: ping\n\n` comment every 15 s.
  - The client reconnects with backoff (1 s, 2 s, 4 s … max 15 s) and re-fetches snapshots after it reconnects.

## Config

- `tsundere_quotes` (bool, default `true`, also when missing from the file): tsundere lines in notifications and on the Dashboard. A `POST /api/config` without it keeps the current value.
- `pingmon.high_ping_ms` (int, default `100`, valid `20`..`2000`, also when missing from the file): latency in ms above which a sample counts as high ping. The widget shows the big latency number in caution orange and draws the part of the sparkline above it in orange; Ping Tracer uses it the same way. `POST /api/config` and `POST /api/pingmon/config` without it keep the current value.

## Existing endpoints (keep behaviour; add auth)

These keep their current request/response shapes. Read `internal/server/server.go` for the exact Go structs. The UI derives its C# models from those structs.

- `GET /api/status` (heavy full status)
- `POST /api/switch`
- `POST /api/action` `{"cmd": "...", "ssid": "..."}`
- `GET|POST /api/config`
- `GET /api/wifi/profiles`
- `POST /api/wifi/connect`
- `GET /api/events` (SSE, full status payload)
- `POST /api/events/clear`
- `/api/pingmon/*`:
  - `status`
  - `history`
  - `stream` (SSE)
  - `start`
  - `stop`
  - `config`
  - `preset/save`
  - `preset/delete`
  - `export.csv`

## New endpoints

### `GET /api/health`
```json
{"ok": true, "version": "x.y.z", "is_admin": true, "active_user": "alice"}
```
- `active_user` is the account name (no SID) of the user whose settings are in use; `""` before anyone logged on and in foreground mode.

### `GET /api/summary`
This is a cheap snapshot built from `engine.Summary()`. Add json tags to that struct.
```json
{
  "mode": "auto",
  "active_link": "primary",
  "failover_policy": "auto",
  "primary_name": "Ethernet",
  "secondary_name": "Wi-Fi",
  "primary_state": "HEALTHY",
  "secondary_state": "HEALTHY",
  "latency_ms": 12.4,
  "pending": false,
  "active_ssid": "MyWifi",
  "quote": "Connection stable. Don't look at me like that, I'm just doing my job!"
}
```
- `quote` is the Dashboard line for the current state, in the user's language; `""` when `tsundere_quotes` is off or the state is still unknown. It only changes when the state category changes: both links down, forced primary, forced secondary, degraded (the active link is degraded or down) or healthy. Right after the mode changes back to `auto` it is an auto-mode line, until the next category change.
- `active_ssid` is `""` when the active link is not Wi-Fi or the SSID is unknown.
- `active_ssid` must come from a cached value, not a fresh netsh call per request.
- Wi-Fi-only mode (`primary_adapter` is `""`): the extra field `wifi_only: true` is present (it is omitted otherwise), `primary_name` and `primary_state` are `""`, `mode` is `auto`, `active_link` is `secondary`, `/api/status` has `primary: null`, and forcing a link answers `409`. `POST /api/config` keeps the current primary when `primary_adapter` is omitted.

### `GET /api/summary/stream` (SSE)
- `event: summary`, `data:` the same object as `GET /api/summary`.
- One message is sent immediately on connect.
- After that a message is sent only when a field changes, except `latency_ms`, which may update at most once per second.
- The same stream carries `event: notification` (see Notifications).

### `GET /api/adapters`
Lists the network adapters that are up or present, so the UI can show a dropdown instead of a typed name.
```json
[
  {"name": "Ethernet", "description": "Realtek PCIe GbE", "type": "ethernet", "status": "up",
   "ipv4": ["192.168.1.10"], "gateway": "192.168.1.1", "is_primary": true, "is_secondary": false,
   "virtual": false}
]
```
- `type`: `ethernet` | `wifi` | `other`
- `status`: `up` | `down`
- `virtual`: `true` for virtual or tunnel adapters (Wi-Fi Direct, Bluetooth PAN, TAP/TUN, Hyper-V vEthernet, VPN and similar). The Settings adapter dropdowns hide them unless "Show all adapters" is on. Loopback is not listed at all.
- `gateway`: the real default gateway taken from the routing table (IP Helper `GetIpForwardTable2` / existing routing package). It is not guessed from private IP ranges. If there is none it is `""`.

### `POST /api/mode`
- Request: `{"mode": "auto"}`
- Response: `200` with the `/api/summary` body.
- Calls `engine.SetMode`, which persists the mode to config.

### `GET /api/wifi/networks`
Returns deduplicated visible Wi-Fi networks for the configured secondary Wi-Fi adapter (best signal per SSID, cached for ~10 s; active `WlanScan` refresh requested at most every 30 s).
```json
{
  "networks": [
    {"ssid": "Office_WiFi", "signal_percent": 86, "has_profile": true, "connected": true},
    {"ssid": "Guest_WiFi", "signal_percent": 44, "has_profile": false, "connected": false}
  ],
  "visibility_unavailable": false
}
```
- When Wi-Fi visibility cannot be queried, returns `200` with `"networks": []`, `"visibility_unavailable": true`, and `"reason"`:
  - `"location_denied"` when Windows denies scanning due to Location privacy settings (`ERROR_ACCESS_DENIED`).
  - `"unavailable"` for other scan failures (WLAN service inactive, missing adapter, non-Windows host).

### `POST /api/quit`
- Request: empty body (`Authorization: Bearer <token>` required, no `Origin` header).
- Response: `200` `{"ok": true}`.
- Foreground backend only: triggers a clean shutdown (restores original route metrics, removes `runtime.json`, closes the HTTP server). Used by `TsundereRoute.exe -quit`.
- The service answers `403`; stop it through the Windows service manager.

## Notifications

The service has no desktop, so it publishes notifications and the UI shows them as Windows toasts.

`event: notification` on `GET /api/summary/stream`:
```json
{"kind": "failover_ask", "title": "...", "body": "...",
 "action": "switch-to-secondary", "action_label": "...", "dismiss_label": "..."}
```
- `kind`: `failover` | `failover_ask` | `recovered` | `recovered_ask` | `wifi_roam_ask`
- `title`, `body` and the button labels are already localized for the active user (`config.language`, empty = that user's Windows display language).
- `action` (optional): `switch-to-secondary` | `switch-to-primary` | `roam-wifi`. The UI turns it into `POST /api/action` with `cmd` `switch_secondary` | `switch_primary` | `roam_wifi` (plus `ssid`); the dismiss button sends `ignore`.
- `ssid`: only with `roam-wifi`.
- `quote` (optional): an extra line the UI shows under the body. Sent with `failover`, `recovered` and `recovered_ask` while `tsundere_quotes` is on.
- While `tsundere_quotes` is on, `failover_ask`, `recovered` and `recovered_ask` also use the tsundere `title` and `body`.
- Notifications are not replayed: one published while no UI is connected is lost.
- `enable_windows_toast`, `toast_cooldown_sec` and `notify_on_recovery` are applied by the backend.
- In `auto` mode, the recovery notification (primary is back) must not offer a "switch back to cable" button, because auto mode switches back by itself.
- Holding notifications during full-screen games (`SHQueryUserNotificationState`) and showing a single summary afterward is handled in the UI process, controlled by the per-user `notifications.hold_during_fullscreen` preference in `ui-state.json` (default `true`).

## Traceroute / MTR

### `POST /api/trace/start`
Starts an MTR trace across the selected adapters (one trace runs at a time; a new start replaces any running trace).
- Request: `{"target": "1.1.1.1", "adapters": ["Ethernet", "Wi-Fi"], "max_hops": 30}`
  - `target` (required): hostname or IPv4 address (IPv6 rejected with `400`).
  - `adapters` (optional): adapter names to bind; if omitted or empty, defaults to all connected non-virtual IPv4 adapters (falling back to any connected IPv4 adapter).
  - `max_hops` (optional, default `30`): valid range `1`..`64`.
- Response: `200` with the `/api/trace/status` payload.

### `POST /api/trace/stop`
Stops the active trace while retaining the last collected hops and verdicts.
- Response: `200` with the `/api/trace/status` payload (`running: false`).

### `GET /api/trace/status`
Returns the current or most recent trace snapshot:
```json
{
  "running": true,
  "gen": 12,
  "target": "1.1.1.1",
  "target_ip": "1.1.1.1",
  "max_hops": 30,
  "started_at_ms": 1700000000000,
  "updated_at_ms": 1700000020000,
  "sessions": [
    {
      "adapter": "Ethernet",
      "source_ip": "192.168.1.10",
      "rounds": 20,
      "reached": true,
      "verdict": {"kind": "healthy"},
      "hops": [
        {"hop": 1, "address": "192.168.1.1", "sent": 20, "received": 20, "loss_pct": 0, "last_ms": 1.2, "avg_ms": 1.3, "best_ms": 0.9, "worst_ms": 2.1, "jitter_ms": 0.3}
      ]
    }
  ]
}
```
- `verdict.kind`: `collecting` (fewer than 20 rounds) | `healthy` | `local_network` (`hop: 1`) | `isp_or_beyond` (`hop: N`) | `destination_unanswered`.
- Unanswered hops have `address: "*"`, `received: 0`, `loss_pct: 100`, and `-1` for latency/jitter fields.

### `GET /api/trace/stream` (SSE)
- `event: snapshot`, `data:` the same object as `GET /api/trace/status`.
- Sends one snapshot immediately on connect, then on each completed round / state change, plus `: ping\n\n` every 15 s.
- If no stream subscriber is connected for 60 s while a trace is running, the backend automatically stops the trace.

### `GET /api/history?days=7`
Returns daily per-link outage counters (`failovers`, `downtime_sec`, `rto_count`) for the last `days` local calendar days (`1`..`30`, default `7`, newest first).
```json
{
  "days": 7,
  "primary_name": "Ethernet",
  "secondary_name": "Wi-Fi",
  "history": [
    {
      "date": "2026-12-11",
      "links": [
        {"name": "Ethernet", "role": "primary", "failovers": 2, "downtime_sec": 192, "rto_count": 14},
        {"name": "Wi-Fi", "role": "secondary", "failovers": 0, "downtime_sec": 0, "rto_count": 1}
      ]
    }
  ]
}
```
- Invalid `days` (not an integer in `1..30`) -> `400 {"error": "days must be between 1 and 30"}`.
- History is persisted for 30 days in `outage-history.json` next to `runtime.json` and is not cleared by `POST /api/events/clear`.
- Empty configured link names (e.g. Wi-Fi-only mode) are omitted.

## Ping Tracer Wi-Fi signal and VPN extensions

- `GET /api/pingmon/status` and `status` in `GET /api/pingmon/stream`:
  - Optional `wifi_signal_percent` (`int`, `0..100`) on the `Status` object when Ping Tracer is running and a Wi-Fi adapter is connected; omitted when disconnected or stopped.
- `GET /api/pingmon/history`:
  - Returns `{"samples": [...], "vpn_changes": [{"t": <ms>, "vpn": "<name or empty>"}]}` where `samples` contains `[t_ms, rtt_ms, status_code]` (or `[t_ms, rtt_ms, status_code, wifi_signal_percent]` when connected) and `vpn_changes` starts with the VPN state at the first sample of the window followed by every transition.
- `GET /api/pingmon/stream`:
  - `delta` maps target ID to `[t_ms, rtt_ms, status_code, ...]` sample tuples.
  - Optional `vpn_changes` (`[{"t": <ms>, "vpn": "<name or empty>"}]`) is included on delta messages only when the active VPN changed since the previous delta.
- Daily CSV log (`pingtracer-YYYY-MM-DD.csv`) and `GET /api/pingmon/export.csv`:
  - Appends `wifi_signal_percent` (`0..100`, empty when no Wi-Fi connection is active) and `vpn` (active VPN adapter name, empty when none) as trailing columns.
