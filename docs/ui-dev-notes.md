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

### Integrating `WidgetHost` (Floating Widget Task)
- `ui/TsundereRoute.UI/Services/WidgetHost.cs` currently provides `IsOpen`, `OpenStateChanged`, `Toggle()`, `Show()`, and `Hide()`.
- `Program.cs` -> `App.ApplyCommandLineOptions` routes `--widget` to `Services.WindowManager.ToggleWidget()`, which calls `WidgetHost.Toggle()`.
- When implementing the real floating widget `Window`:
  - Inject `AppServices` into `WidgetHost` (or construct the widget window inside `WidgetHost.Show()`).
  - Either register the widget `Window` with `Services.WindowManager.RegisterWindow(widgetWindow)` (and unregister/close on hide) OR keep updating `WidgetHost.IsOpen` (setting `IsOpen = false` when the widget window closes). `WindowManager` automatically keeps the app alive while the widget is open and exits cleanly once both `MainWindow` and the widget are closed.

## Deviations kept from task C
1. **Separate `TsundereRoute.UI.Core` class library**: Placed non-UI models, services, and localization in `ui/TsundereRoute.UI.Core` (explicitly allowed by the spec) so `dotnet test ui/TsundereRoute.UI.Tests` runs directly on AnyCPU without requiring `-p:Platform=x64` or WinUI XAML/WinAppSDK packaging in the test runner.
2. **Cross-elevation PID check in `RuntimeInfoProvider`**: Since the Go backend runs elevated and the UI runs as a normal user, `Process.HasExited` can throw `Win32Exception (Access Denied)`. `DefaultIsProcessAlive` uses Win32 `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `GetExitCodeProcess` (treating `ERROR_ACCESS_DENIED` as alive) before falling back to `Process.GetProcessById`.
3. **Settings page includes live language picker**: Added a minimal `ComboBox` (`System default` / `English` / `Bahasa Indonesia`) on `SettingsPage` alongside the placeholder card so live `Localizer` switching is immediately exercisable before the full Settings task lands.
4. **MainWindow hide-while-widget-open behavior in `WindowManager`**: In WinUI 3, destroying the last `Window` terminates the XAML message loop. When `WidgetHost.IsOpen` (or another tracked window) is open and the user closes `MainWindow`, `WindowManager` saves bounds, cancels close, and calls `AppWindow.Hide()`; once all windows and `WidgetHost` close, `MainWindow` is closed and `Application.Current.Exit()` runs.

