# TsundereRoute local API contract (native UI)

This is the contract between the Go backend (`TsundereRoute.exe`, runs elevated) and the WinUI 3 app (`TsundereRoute.UI.exe`, runs as a normal user). Backend and UI are built in parallel against it. If you need a change, ask the coordinator first. Do not change the contract on your own.

## Discovery and auth

- The backend listens on `config.listen_addr` (default `127.0.0.1:9099`) and must bind loopback only.
- At every start the backend generates a random token: 32 bytes from `crypto/rand`, hex-encoded.
- It then writes `runtime.json` into `desktop.DataDir()` (`%LOCALAPPDATA%\TsundereRoute\runtime.json`), atomically (temp file + rename):
  ```json
  {"base_url": "http://127.0.0.1:9099", "token": "<hex>", "pid": 1234, "version": "x.y.z"}
  ```
- On clean shutdown the backend deletes `runtime.json`.
- The UI reads `runtime.json` to find the backend. If the file is missing, or the pid is not running, the UI shows "backend not running" and retries every 2 s.
- **Every** `/api/*` request must carry `Authorization: Bearer <token>`. This includes SSE streams.
  - Missing or wrong token → `401 {"error":"unauthorized"}`.
  - Compare tokens with `crypto/subtle.ConstantTimeCompare`.
- Any request that has an `Origin` header → `403 {"error":"forbidden"}`. This blocks browser CSRF now that there is no web UI.
- The `tsundereroute://` toast handler (`-action` flag) reads `runtime.json` and sends the token in the same way.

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
{"ok": true, "version": "x.y.z", "is_admin": true}
```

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
  "active_ssid": "MyWifi"
}
```
- `active_ssid` is `""` when the active link is not Wi-Fi or the SSID is unknown.
- `active_ssid` must come from a cached value, not a fresh netsh call per request.

### `GET /api/summary/stream` (SSE)
- `event: summary`, `data:` the same object as `GET /api/summary`.
- One message is sent immediately on connect.
- After that a message is sent only when a field changes, except `latency_ms`, which may update at most once per second.

### `GET /api/adapters`
Lists the network adapters that are up or present, so the UI can show a dropdown instead of a typed name.
```json
[
  {"name": "Ethernet", "description": "Realtek PCIe GbE", "type": "ethernet", "status": "up",
   "ipv4": ["192.168.1.10"], "gateway": "192.168.1.1", "is_primary": true, "is_secondary": false}
]
```
- `type`: `ethernet` | `wifi` | `other`
- `status`: `up` | `down`
- `gateway`: the real default gateway taken from the routing table (IP Helper `GetIpForwardTable2` / existing routing package). It is not guessed from private IP ranges. If there is none it is `""`.

### `POST /api/mode`
- Request: `{"mode": "auto"}`
- Response: `200` with the `/api/summary` body.
- Calls `engine.SetMode`, which persists the mode to config.

### `POST /api/quit`
- Request: empty body (`Authorization: Bearer <token>` required, no `Origin` header).
- Response: `200` `{"ok": true}`.
- Triggers a clean backend shutdown (restores original route metrics, removes `runtime.json`, closes the HTTP server, and exits the tray loop). Used by `TsundereRoute.exe -quit` during upgrades and uninstalls.

## Notifications (backend only)

- Toast text comes from `internal/i18n` in the configured language (`config.language`, empty = system language).
- In `auto` mode, the recovery toast (primary is back) must not offer a "switch back to cable" button, because auto mode switches back by itself.
