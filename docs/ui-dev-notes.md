# Native UI developer notes

These notes come from task C (the WinUI shell). Read them before adding pages or the widget.

## Integration Notes for Follow-Up Tasks (Pages & Widget)

### Adding or Replacing a Page
1. Existing page classes live in `ui/TsundereRoute.UI/Pages/`: `DashboardPage`, `PingTracerPage`, `SettingsPage`, `AboutPage`.
2. `MainWindow.NavigateTo(string pageKey)` passes `AppServices` as `NavigationEventArgs.Parameter` (pages can also fall back to `App.CurrentApp?.Services`).
3. To add a new route:
   - Add the `Page` under `ui/TsundereRoute.UI/Pages/`.
   - Register the key -> `Type` mapping in `MainWindow.PageRoutes` and add a `NavigationViewItem` with matching `Tag` in `MainWindow.xaml` (plus localize its label in `MainWindow.ApplyLocalizedText()` and `StringCatalog`).
   - Add the key to `CommandLineOptions.NormalizePage` if it should be reachable via `--page <name>`.

### Using `SummaryStore`, `ApiClient`, `SseClient`, and `Localizer`
- All singletons are exposed from `AppServices` (received via `e.Parameter as AppServices` in `OnNavigatedTo`, or via `App.CurrentApp!.Services`):
  - **`Services.SummaryStore`**: Subscribe to `PropertyChanged` in `OnNavigatedTo` and unsubscribe in `OnNavigatedFrom`. Properties (`ConnectionState`, `Summary`, `IsConnected`, `ShowConnectionBanner`) are already marshaled onto the UI thread via `DispatcherQueueUiDispatcher`.
  - **`Services.ApiClient`**: Typed async methods cover every endpoint in `docs/api-contract.md` (`/api/health`, `/api/summary`, `/api/adapters`, `/api/mode`, `/api/status`, `/api/switch`, `/api/action`, `/api/config`, `/api/wifi/*`, `/api/events/clear`, `/api/pingmon/*`). Bearer auth and single-retry 401 token refresh are handled automatically. Catch `BackendNotRunningException`, `ApiUnauthorizedException`, and `ApiException`.
  - **`Services.CreateSseClient("/api/events")` or `Services.CreateSseClient("/api/pingmon/stream")`**: Creates a dedicated `SseClient` sharing the streaming `HttpClient` and `RuntimeInfoProvider` (handles Bearer auth, 401 refresh, reconnect backoff, and `Connected(isReconnect)` / `Disconnected` / `EventReceived`). Dispose it when the page unloads.
  - **`Services.Localizer`**: Add EN + ID keys to `ui/TsundereRoute.UI.Core/Localization/StringCatalog.cs` (note: `LocalizerTests.AllEnglishKeysExistInIndonesianCatalog` enforces key parity!). Read via `Services.Localizer["Key"]` or `Format(...)`, and subscribe to `LanguageChanged` (or `PropertyChanged`) in `OnNavigatedTo` / unsubscribe in `OnNavigatedFrom` so strings update live without restarting.
  - **`StatusVisualHelper`**: Use `StatusVisualHelper.GetStateBrush(state, isFailoverActive)` and `GetLocalizedState` / `GetLocalizedMode` for consistent Fluent semantic colors (`StatusHealthyBrush`, `StatusDegradedBrush`, `StatusDownBrush`, `StatusUnknownBrush`).

### App lifetime, tray and notifications
- Two processes. `TsundereRoute.Tray.exe` (`ui/TsundereRoute.Tray`, NativeAOT, raw Win32, no WinUI) is always on: tray icon and menu, balloons for backend notifications (with the fullscreen hold gate), the daily update check, autostart, and starting the UI on demand. `TsundereRoute.UI.exe` (WinUI 3) only lives while the main window or the widget is open; `WindowManager.EvaluateExit()` ends it when both are closed (`UiExitPolicy`). The last page is saved in `ui-state.json` so a reopened UI returns to it.
- Installed side by side: `{app}\ui\TsundereRoute.UI.exe` and `{app}\tray\TsundereRoute.Tray.exe`. The UI starts the tray when its per-session mutex is missing (`TrayLink.EnsureRunning`); the tray never needs the UI to run.
- Tray command line: `--tray` (run), `--show`, `--page <name>`, `--widget`, `--install-update`, `--refresh`, `--quit` (closes the UI, then the tray), `--autostart on|off|register`. A second launch hands its command to the running tray with `WM_COPYDATA`. The UI sends `--refresh` after Settings saved language/quotes or the fullscreen hold so the tray re-reads them.
- UI command line: `--show`, `--page <name>`, `--widget`, `--restore-widget` (widget only, if it was open), `--install-update` (About page and start the download), `--quit`. A running UI takes these through its single-instance redirect.
- The sign-in entry (HKCU Run, value `TsundereRoute`) points at the tray exe; the tray rewrites an old UI-exe entry on start without touching StartupApproved (`StartupMigration`).
- Shared code the tray uses lives in `TsundereRoute.UI.Core`, which must stay AOT-safe: JSON goes through `CoreJsonContext`/`StateJsonContext` (source generation); add every new API type there (a test checks the client signatures). Publish the tray with `dotnet publish ui/TsundereRoute.Tray -c Release -r win-x64`; warnings fail the build.
- Notifications are real Windows toasts (built-in WinRT `ToastNotificationManager`, no Windows App SDK) with their buttons, built by `ToastXmlBuilder` and routed by `ToastActions` (Core). Foreground activation: clicks come back through `ToastNotification.Activated` in the running tray. Backend buttons run in the tray (`ApiClient`); body click opens the app (About for the update toast); "Update now" opens About and installs. Toasts need an AppUserModelID: the tray sets `TsundereRoute.Tray` explicitly and the installer's Start Menu and desktop shortcuts (name and icon "TsundereRoute", which brand the toasts) carry the same ID and start `TsundereRoute.Tray.exe --show`. A click on an Action Center entry after the tray exited is not handled (there is no COM activator). A tray balloon is only the fallback if the toast API throws.
- Tray icons are in `ui/TsundereRoute.UI/Assets/Tray/` (linked into the tray); regenerate them with `go run ./scripts/trayicons`.
- `WidgetHost` owns the floating widget: `Toggle()`, `Show()`, `Hide()`, and `Shutdown()` (closes it on quit but remembers it was open).

### Updates and diagnostics
- `UI.Core/Updates`: `UpdateService` (GitHub request, URL allowlist, checksum) and `UpdateController` (24 h throttle, state shown by `MainWindow`'s InfoBar and the About page). Preferences are in `ui-state.json` under `update`.
- The app version is the assembly informational version. Builds without one are `dev` and never check; to try the flow, build with `-p:InformationalVersion=0.0.1`.
- `UI.Core/Diagnostics`: `DiagnosticsExporter` writes the zip and `DiagnosticsMasker` masks it. Any new personal data added to logs or API output needs a masking rule. The service logs are read straight from `%ProgramData%`, whose ACL lets signed-in users read them.

## Deviations kept from task C
1. **Separate `TsundereRoute.UI.Core` class library**: Placed non-UI models, services, and localization in `ui/TsundereRoute.UI.Core` (explicitly allowed by the spec) so `dotnet test ui/TsundereRoute.UI.Tests` runs directly on AnyCPU without requiring `-p:Platform=x64` or WinUI XAML/WinAppSDK packaging in the test runner.
2. **Cross-account PID check in `RuntimeInfoProvider`**: Since the backend runs as LocalSystem and the UI runs as a normal user, `Process.HasExited` can throw `Win32Exception (Access Denied)`. `DefaultIsProcessAlive` uses Win32 `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `GetExitCodeProcess` (treating `ERROR_ACCESS_DENIED` as alive) before falling back to `Process.GetProcessById`.
3. **Settings page includes live language picker**: Added a minimal `ComboBox` (`System default` / `English` / `Bahasa Indonesia`) on `SettingsPage` alongside the placeholder card so live `Localizer` switching is immediately exercisable before the full Settings task lands.
