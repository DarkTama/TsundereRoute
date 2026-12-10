# Security Policy

## Supported versions

Only the latest release of TsundereRoute receives security fixes. Please update to the latest release from the [Releases](https://github.com/DarkTama/TsundereRoute/releases) page before reporting an issue, and confirm that it still happens there.

## Reporting a vulnerability

**Please do not open a public issue for security problems.**

Report vulnerabilities privately through GitHub Security Advisories:

1. Go to the [Security tab](https://github.com/DarkTama/TsundereRoute/security) of the repository.
2. Click **Report a vulnerability**.
3. Describe the issue, the steps to reproduce it, the affected version, and the impact you expect.

You can expect an initial response within 7 days. Once the issue is confirmed, the fix will be prepared in a private advisory and released with a credited advisory, unless you prefer to stay anonymous.

## Scope

The following areas are in scope:

- **Local API:** The backend binds to loopback only and authenticates requests with a per-run Bearer token written to a runtime file that interactive users can read. Bypasses of the token check, the `Origin` rejection, loopback binding, or any other way for a non-local or unauthorized caller to control the backend are in scope.
- **Elevation and the backend service:** Privilege escalation, unsafe handling of elevated processes, or any path by which a standard user can make the LocalSystem service run code or write files it should not, including through the per-user settings it reads.
- **Installer:** Problems in the Inno Setup installer or the files it places on disk, such as unsafe file permissions or DLL search-order issues.
- **Notification actions:** Abuse of the toast buttons or their activation arguments.

Out of scope: issues that need physical access to an unlocked machine, social engineering, denial of service by running the app's own processes, and vulnerabilities in third-party software that are not triggered by TsundereRoute.
