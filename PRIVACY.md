# Privacy policy

Bahasa Indonesia: [PRIVACY.id.md](PRIVACY.id.md)

TsundereRoute does not collect data about you. It has no telemetry, no analytics, no crash reporting and no accounts. The developer never receives anything from your PC.

## What is stored on your PC

- **Your settings and app state**, per Windows user, in `%LOCALAPPDATA%\TsundereRoute`: the settings file, the UI state (window, widget and update preferences) and, for a development backend, its runtime file.
- **Service logs and ping logs**, in `%ProgramData%\TsundereRoute\logs`, plus the runtime file the service writes to `%ProgramData%\TsundereRoute`. Ping logs are daily CSV files. The logs can contain IP addresses, Wi-Fi network names and ping targets.
- **Update downloads**, in `%TEMP%\TsundereRoute-update`, only while you install an update.

Everything stays on your PC unless you share it yourself.

## Connections the app makes

- **Pings and probes to your targets.** TsundereRoute pings the targets you configure, such as your gateways or websites you choose to monitor. Each target sees your public IP address and that you sent it traffic.
- **Update check.** About once a day, the app asks the GitHub API (`api.github.com`) for the latest release. GitHub sees your IP address, as with any web request. You can turn this off in Settings with **Check for updates automatically**, and you can still check by hand on the About page.
- **Update download.** Only when you click **Update now**, the app downloads the installer and its checksum file from GitHub Releases and checks the checksum before it runs the installer.

The local API that the app uses to talk to the service listens only on `127.0.0.1` (this PC). It is not reachable from the network.

## Diagnostics export

**Export diagnostics** on the About page saves a zip file to a location you choose. It holds versions, your settings and the last 7 days of logs, with Wi-Fi network names, IP and MAC addresses, user and computer names and the API token replaced by placeholders. Nothing is sent anywhere. Check the file before you share it, because host names you typed as ping targets are not masked.

## Deleting your data

Uninstalling TsundereRoute removes the app, the service and the start-at-sign-in entry, but it keeps your settings and logs. To delete everything, also delete these folders:

- `%LOCALAPPDATA%\TsundereRoute`
- `%ProgramData%\TsundereRoute`
- `%TEMP%\TsundereRoute-update`, if it exists

## Contact

Questions and bug reports: [GitHub issues](https://github.com/DarkTama/TsundereRoute/issues). For security problems, use a [private security advisory](https://github.com/DarkTama/TsundereRoute/security/advisories/new) and read [SECURITY.md](SECURITY.md). Do not put private data in a public issue.

## Changes to this policy

Changes are described in [CHANGELOG.md](CHANGELOG.md) and take effect with the release that includes them.
